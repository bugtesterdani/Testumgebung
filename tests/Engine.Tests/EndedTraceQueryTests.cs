using Testumgebung.Contracts;
using Testumgebung.Domain.Curves;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Results;
using System.Text;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class EndedTraceQueryTests
{
    [Fact]
    public async Task Duration_end_without_stable_target_exits_until_loop_and_dut_on_first_repeated_query()
    {
        var repeat = Group("repeat").Add(
            Block(BlockCatalog.Wait, "wait", ("Dauer", "250")),
            Point("point", ("StabilesZiel", "stable")),
            Steps.Rate("iteration-tail", ResultRating.Pass));
        repeat.Repetition = new Repetition(RepeatMode.Until, Expression: "stable");
        var dut = Dut().Var("stable", VarType.Bool, false).Add(
            Start("start", (TraceBlocks.TargetEnabledParameter, "true"), ("ZielbandMin", "8"), ("ZielbandMax", "9")),
            Point("seed"), repeat, Steps.Rate("dut-tail", ResultRating.Pass));
        dut.ExitGroup = Group("exit").Add(Block(TraceBlocks.Stop, "cleanup"));
        using var stream = new MemoryStream();
        using var recorder = new RunTraceRecorder(() => stream, new { Program = "Messpunkt ergänzen" });
        var run = new TestRun(Test(Group("loop").Add(dut)), new TestRunOptions { Clock = new VirtualClock(), Trace = recorder });
        recorder.Attach(run);
        var result = await run.RunAsync().Within();
        recorder.Complete(result);
        Assert.True(recorder.WaitForClose(TimeSpan.FromSeconds(2)));
        var trace = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("GroupIterationStarted", trace);
        Assert.Contains("stabiles Zielband wurde nicht erreicht", trace);
        Assert.Contains("Wiederholung", trace);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.False(result.OperatorAbort);
        Assert.Equal(new[] { ResultRating.NResult, ResultRating.Error, ResultRating.Error }, run.Steps("point").Select(s => s.Rating));
        Assert.Contains("stabiles Zielband wurde nicht erreicht", run.Steps("point").ElementAt(1).Message);
        Assert.Contains("Wiederholung", run.Steps("point").Last().Message);
        Assert.Equal(2, run.Steps("iteration-tail").Count());
        Assert.Empty(run.Steps("dut-tail"));
        Assert.Single(run.Steps("cleanup"));
        Assert.Equal(ResultRating.Error, Assert.Single(run.Events.OfType<DutRunCompleted>()).Status.Rating);
    }

    [Theory]
    [InlineData(TraceBlocks.AfterEndAutomatic, false, 1, ResultRating.NResult)]
    [InlineData(TraceBlocks.AfterEndAutomatic, false, 3, ResultRating.Error)]
    [InlineData(TraceBlocks.AfterEndIgnore, false, 3, ResultRating.NResult)]
    [InlineData(TraceBlocks.AfterEndError, false, 1, ResultRating.Error)]
    [InlineData(TraceBlocks.AfterEndIgnore, true, 3, ResultRating.NResult)]
    [InlineData(TraceBlocks.AfterEndAutomatic, true, 1, ResultRating.NResult)]
    public async Task Ended_policy_preserves_straight_line_and_ignore_but_errors_exit_immediately(
        string mode, bool legacyExit, int count, ResultRating expected)
    {
        var repeat = Group("repeat").Add(Point("query", ("Werte", "missingVariable"),
            (TraceBlocks.AfterEndCallParameter, mode), (TraceBlocks.ExitDutOnEndParameter, legacyExit ? "true" : "false")),
            Steps.Rate("tail", ResultRating.Pass));
        repeat.Repetition = Repetition.Times(count);
        var dut = Dut().Add(Start("start"), Point("seed", ("Zeit", "0")), Point("end", ("Zeit", "0.5")), repeat,
            Steps.Rate("dut-tail", ResultRating.Pass));
        dut.ExitGroup = Group("exit").Add(Block(TraceBlocks.Stop, "cleanup"));
        var run = new TestRun(Test(Group("loop").Add(dut)), new TestRunOptions { Clock = new VirtualClock() });
        await run.RunAsync().Within();
        var queries = run.Steps("query").ToArray();
        Assert.Equal(expected, queries[^1].Rating);
        var exits = expected == ResultRating.Error || legacyExit;
        Assert.Equal(exits ? (expected == ResultRating.Error && mode == TraceBlocks.AfterEndAutomatic ? 2 : 1) : count, queries.Length);
        Assert.Equal(exits ? queries.Length - 1 : count, run.Steps("tail").Count());
        Assert.Equal(exits ? 0 : 1, run.Steps("dut-tail").Count());
        Assert.Single(run.Steps("cleanup"));
        Assert.Equal(expected == ResultRating.Error ? ResultRating.Error : ResultRating.Pass, run.GroupResult("dut").Rating);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Error_without_active_regular_dut_does_not_skip_the_bounded_loop(bool inExit)
    {
        var steps = Group("bounded").Add(Point("query", (TraceBlocks.AfterEndCallParameter, TraceBlocks.AfterEndError)),
            Steps.Rate("tail", ResultRating.Pass));
        steps.Repetition = Repetition.Times(3);
        var container = inExit ? Dut() : Group("container");
        container.Add(Start("start"), Point("seed", ("Zeit", "0")), Point("end", ("Zeit", "0.5")));
        if (inExit) container.ExitGroup = Group("exit").Add(steps, Block(TraceBlocks.Stop, "cleanup"));
        else container.Add(steps, Block(TraceBlocks.Stop, "cleanup"));
        var run = new TestRun(Test(Group("loop").Add(container)), new TestRunOptions { Clock = new VirtualClock() });
        await run.RunAsync().Within();
        Assert.Equal(3, run.Steps("query").Count());
        Assert.All(run.Steps("query"), s => Assert.Equal(ResultRating.Error, s.Rating));
        Assert.Equal(3, run.Steps("tail").Count());
        Assert.Single(run.Steps("cleanup"));
    }

    [Fact]
    public void Query_history_is_atomic_per_owner_recording_and_step_and_restart_clears_it()
    {
        var recordings = new EnvelopeRecordings();
        void Begin(string owner, string name) => recordings.Start(owner, name, [new("U", "V", null)],
            DateTimeOffset.UnixEpoch, duration: 1, formula: new FormulaLimits("0", "10"));
        Begin("one", "trace"); Begin("two", "trace"); Begin("one", "other");
        var firstCalls = 0;
        Parallel.For(0, 100, _ => { if (!recordings.RegisterQuery("one", "trace", "point")) Interlocked.Increment(ref firstCalls); });
        Assert.Equal(1, firstCalls);
        Assert.False(recordings.RegisterQuery("two", "trace", "point"));
        Assert.False(recordings.RegisterQuery("one", "other", "point"));
        Assert.False(recordings.RegisterQuery("one", "trace", "other-step"));
        recordings.Add("one", "trace", 0, [5], DateTimeOffset.UnixEpoch);
        recordings.Add("one", "trace", 1, [5], DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.True(recordings.IsEnded("one", "trace"));
        Assert.True(recordings.RegisterQuery("one", "trace", "point"));
        // Restart of an automatically ended recording replaces its query history.
        Begin("one", "trace");
        Assert.False(recordings.RegisterQuery("one", "trace", "point"));
        Assert.True(recordings.RegisterQuery("two", "trace", "point"));
        recordings.CloseOwner("one");
        Assert.Throws<InvalidOperationException>(() => recordings.RegisterQuery("one", "trace", "point"));
    }

    [Theory]
    [InlineData(TraceBlocks.AfterEndAutomatic)]
    [InlineData(TraceBlocks.AfterEndIgnore)]
    [InlineData(TraceBlocks.AfterEndError)]
    public void Default_is_absent_and_explicit_modes_roundtrip_without_changing_legacy_exit_selection(string mode)
    {
        var point = Point("point");
        Assert.False(point.Parameters.ContainsKey(TraceBlocks.AfterEndCallParameter));
        var project = new TestProject(Test(Group("loop").Add(point)));
        var serializer = new ProjectSerializer();
        var legacy = serializer.Serialize(project);
        var package = ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch);
        Assert.Empty(ReleasePackage.Open(package.Bytes).Problems);
        Assert.Equal(legacy, serializer.Serialize(serializer.Deserialize(legacy)));
        point.Parameters[TraceBlocks.AfterEndCallParameter] = mode;
        var json = serializer.Serialize(project);
        if (mode == TraceBlocks.AfterEndAutomatic)
        {
            Assert.Equal(legacy, json);
            Assert.Equal(package.Manifest.Entries, ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Manifest.Entries);
        }
        else Assert.Contains(TraceBlocks.AfterEndCallParameter, json);
        var loaded = serializer.Deserialize(json).Definition.Find("point") as StepDefinition;
        Assert.NotNull(loaded);
        Assert.Equal(mode, new BlockParameters(BlockCatalog.Default.Get(TraceBlocks.Point), loaded.Parameters).Choice(TraceBlocks.AfterEndCallParameter));
        Assert.Equal(TraceEndOptions.Continue, loaded.Parameters[TraceEndOptions.Parameter]);
        Assert.Empty(BlockCatalog.Default.Rebuild(loaded));
        Assert.Empty(BlockCatalog.Default.Rebuild(point));
        Assert.Equal(mode != TraceBlocks.AfterEndAutomatic, point.Parameters.ContainsKey(TraceBlocks.AfterEndCallParameter));
    }

    [Fact]
    public void Choices_are_distinct_from_legacy_exit_policy_and_invalid_mode_is_reported()
    {
        var descriptor = BlockCatalog.Default.Get(TraceBlocks.Point);
        Assert.Equal(descriptor.Parameters.Count, descriptor.Parameters.Select(p => p.Name).Distinct().Count());
        var mode = Assert.Single(descriptor.Parameters, p => p.Name == TraceBlocks.AfterEndCallParameter);
        Assert.Equal("Aufruf nach Aufnahmeende", mode.Label);
        Assert.Equal(TraceBlocks.AfterEndAutomatic, mode.Default);
        Assert.Equal(new[] { TraceBlocks.AfterEndAutomatic, TraceBlocks.AfterEndIgnore, TraceBlocks.AfterEndError }, mode.Choices);
        var point = Point("invalid", (TraceBlocks.AfterEndCallParameter, "unknown"));
        Assert.NotEmpty(BlockCatalog.Default.Rebuild(point));
    }

    private static GroupDefinition Dut()
    {
        var group = Group("dut").Var("Kennung", VarType.String, "DUT-1"); group.IsDutRun = true; return group;
    }
    private static StepDefinition Start(string id, params (string Key, string Value)[] extra) => Block(TraceBlocks.Start, id,
        [("Grenzauswertung", TraceBlocks.FormulaBand), ("Untergrenzenformel", "0"), ("Obergrenzenformel", "10"), ("Dauer", "0.5"), .. extra]);
    private static StepDefinition Point(string id, params (string Key, string Value)[] extra) => Block(TraceBlocks.Point, id, [("Werte", "5"), .. extra]);
    private static StepDefinition Block(string type, string id, params (string Key, string Value)[] values)
        => BlockCatalog.Default.Create(type, id, id, values.GroupBy(v => v.Key).ToDictionary(g => g.Key, g => g.Last().Value));
}
