using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class LoopWatchdogTests
{
    private static LoopWatchdogOptions Limit(int rounds = 10) => new(Runden: rounds);
    private static Repetition Repeat(RepeatMode mode) => new(mode, Expression: mode == RepeatMode.While ? "true" : mode == RepeatMode.Until ? "false" : null);
    private static bool IsWatchdog(Diagnostic item) => item.Message.StartsWith("Endlosschleife ohne Fortschritt:", StringComparison.Ordinal);
    private static StepDefinition Work(string id, Func<IStepContext, Task<StepOutcome>> action) => new(id, id, new DelegateAction(action));

    [Theory]
    [InlineData(RepeatMode.Until, true)]
    [InlineData(RepeatMode.While, false)]
    [InlineData(RepeatMode.Endless, true)]
    [InlineData(RepeatMode.Until, false)]
    public async Task Empty_loop_stops_at_limit_with_error_and_only_regular_dut_requests_exit(RepeatMode mode, bool dut)
    {
        var empty = Group("empty").Add(Steps.Code("no-op", "no-op", _ => StepOutcome.Unrated()));
        empty.Repetition = Repeat(mode);
        var container = Group("container").Add(empty, Steps.Rate("after", ResultRating.Pass));
        if (dut) { container.IsDutRun = true; container.Var("Kennung", VarType.String, "DUT-1"); }
        container.ExitGroup = Group("exit").Add(Steps.Rate("cleanup", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(container)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "empty", 25);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.False(result.OperatorAbort);
        Assert.Equal(10, run.Steps("no-op").Count());
        var diagnostic = Assert.Single(run.Events.OfType<Diagnostic>(), IsWatchdog);
        Assert.Contains("10 Runden", diagnostic.Message);
        Assert.Equal(dut ? 0 : 1, run.Steps("after").Count());
        Assert.Single(run.Steps("cleanup"));
    }

    [Theory]
    [InlineData("pass")]
    [InlineData("fail")]
    [InlineData("error")]
    [InlineData("wait")]
    [InlineData("device")]
    [InlineData("operator")]
    [InlineData("reported-data")]
    public async Task Real_work_prevents_the_guard_even_when_the_loop_expression_never_changes(string source)
    {
        var group = Group("busy"); group.Repetition = Repetition.Endless;
        group.Add(Work("work", async ctx =>
        {
            switch (source)
            {
                case "pass": return StepOutcome.Pass();
                case "fail": return StepOutcome.Fail();
                case "error": return StepOutcome.Error("expected");
                case "wait": await ctx.Clock.Delay(TimeSpan.FromMilliseconds(10), ctx.CancellationToken); break;
                case "device": await ctx.ReadAsync("R"); break;
                case "operator": await ctx.AskOperatorAsync(new(OperatorPromptKind.Instruction, "Confirm")); break;
                case "reported-data": ctx.ReportProgress(); break;
            }
            return StepOutcome.Unrated();
        }));
        var adapter = new SimulationAdapter();
        adapter.SetInput("x", 5);
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions
        {
            Clock = new VirtualClock(), LoopWatchdog = Limit(),
            Hardware = new HardwareRegistry().Bind("R", adapter, "x"), Operator = new Answers()
        });
        AbortAfter(run, "busy", 25);
        await Execute(run);
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
        Assert.Equal(25, run.Events.OfType<GroupIterationStarted>().Count(e => e.NodeId == "busy"));
        Assert.True(run.OperatorAborted);
        if (source is "wait" or "device" or "operator" or "reported-data")
            Assert.All(run.Steps("work"), step => Assert.Equal(ResultRating.NResult, step.Rating));
    }

    [Fact]
    public async Task Nonwaiting_display_and_unrelated_variable_changes_do_not_count_as_progress()
    {
        var group = Group("empty").Var("unrelated", VarType.Int, 0).Add(Work("display", async ctx =>
        {
            ctx.Set("unrelated", (long)ctx.Get("unrelated") + 1);
            await ctx.AskOperatorAsync(new(OperatorPromptKind.Instruction, "No wait", WaitForAnswer: false));
            return StepOutcome.Unrated();
        }));
        group.Repetition = new(RepeatMode.Until, Expression: "false");
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "empty", 25);
        await Execute(run);
        Assert.Equal(10, run.Steps("display").Count());
        Assert.Single(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Fact]
    public async Task Changing_expression_variable_allows_a_large_computation_loop()
    {
        var group = Group("calculation").Var("i", VarType.Int, 0).Add(Steps.Code("increment", "increment", ctx =>
        { ctx.Set("i", (long)ctx.Get("i") + 1); return StepOutcome.Unrated(); }));
        group.Repetition = new(RepeatMode.While, Expression: "i < 100000");
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit(), EventHistoryLimit = 100 });
        AbortAfter(run, "calculation", 100001);
        await Execute(run);
        Assert.Equal(100000, run.GroupResult("calculation").Iterations);
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Theory]
    [InlineData(true, 0, 25)]
    [InlineData(false, null, 25)]
    [InlineData(true, 12, 12)]
    [InlineData(false, 12, 12)]
    public async Task Disabled_and_custom_group_overrides_are_honored(bool enabled, int? own, int expected)
    {
        var group = Group("guarded"); group.Repetition = Repetition.Endless; group.LoopWatchdogRounds = own;
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = new(enabled, 10) });
        AbortAfter(run, "guarded", 25);
        await Execute(run);
        Assert.Equal(expected, run.Events.OfType<GroupIterationStarted>().Count(e => e.NodeId == "guarded"));
        Assert.Equal(expected == 12 ? 1 : 0, run.Events.OfType<Diagnostic>().Count(IsWatchdog));
    }

    [Fact]
    public async Task Default_guard_covers_continuous_main_loop()
    {
        var run = new TestRun(Test(Group("loop")), new TestRunOptions { Clock = new VirtualClock(), ContinuousLoop = true });
        AbortAfter(run, "loop", 1001);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.Equal(1000, run.GroupResult("loop").Iterations);
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, null, false)]
    [InlineData(true, 0, true)]
    [InlineData(false, null, true)]
    public async Task Nested_condition_progress_is_independent_of_inner_watchdog(bool enabled, int? own, bool parallel)
    {
        var inner = Group("inner").Var("i", VarType.Int, 0).Add(Work("increment", async ctx =>
        {
            if (parallel) await Task.Yield();
            ctx.Set("i", (long)ctx.Get("i") + 1);
            return StepOutcome.Unrated();
        }));
        inner.Repetition = new(RepeatMode.Until, Expression: "i >= 2");
        inner.LoopWatchdogRounds = own;
        inner.Parallel = parallel;
        if (parallel) inner.Add(Steps.Code("no-op", "no-op", _ => StepOutcome.Unrated()));
        var outer = Group("outer").Add(inner);
        outer.Repetition = Repetition.Endless;
        outer.LoopWatchdogRounds = 10;
        var run = new TestRun(Test(Group("loop").Add(outer)), new TestRunOptions
            { Clock = new VirtualClock(), LoopWatchdog = new(enabled, 10) });
        AbortAfter(run, "outer", 25);
        var result = await Execute(run);
        Assert.True(result.OperatorAbort);
        Assert.Equal(48, run.Steps("increment").Count());
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Fact]
    public async Task Disabled_inner_watchdog_does_not_promote_unrelated_variable_changes()
    {
        var inner = Group("inner").Var("i", VarType.Int, 0).Add(Steps.Code("increment", "increment", ctx =>
        { ctx.Set("i", (long)ctx.Get("i") + 1); return StepOutcome.Unrated(); }));
        inner.Repetition = new(RepeatMode.Until, Expression: "true");
        inner.LoopWatchdogRounds = 0;
        var outer = Group("outer").Add(inner); outer.Repetition = Repetition.Endless;
        var run = new TestRun(Test(Group("loop").Add(outer)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "outer", 25);
        var result = await Execute(run);
        Assert.False(result.OperatorAbort);
        Assert.Equal(10, run.GroupResult("outer").Iterations);
        Assert.Single(run.Events.OfType<Diagnostic>(), IsWatchdog);
        Assert.Equal(10, run.Steps("increment").Count());
    }

    [Theory]
    [InlineData(RepeatMode.Once)]
    [InlineData(RepeatMode.Count)]
    [InlineData(RepeatMode.Duration)]
    public async Task Bounded_modes_are_not_guarded(RepeatMode mode)
    {
        var group = Group("bounded").Add(Work("tick", async ctx =>
        { await ctx.Clock.Delay(TimeSpan.FromMilliseconds(1), ctx.CancellationToken); return StepOutcome.Unrated(); }));
        group.Repetition = new(mode, Count: 25, Duration: TimeSpan.FromMilliseconds(25));
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        await Execute(run);
        Assert.Equal(mode == RepeatMode.Once ? 1 : 25, run.Steps("tick").Count());
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nested_and_parallel_work_marks_all_surrounding_repetitions(bool parallel)
    {
        var inner = Group("inner").Var("i", VarType.Int, 0).Add(Work("work", async ctx =>
        {
            if (parallel) await Task.Yield();
            ctx.Set("i", (long)ctx.Get("i") + 1);
            if (parallel) ctx.ReportProgress();
            return StepOutcome.Unrated();
        }));
        inner.Parallel = parallel;
        if (parallel) inner.Add(Steps.Code("no-op", "no-op", _ => StepOutcome.Unrated()));
        inner.Repetition = new(RepeatMode.Until, Expression: "i >= 2");
        var outer = Group("outer").Add(inner); outer.Repetition = Repetition.Endless;
        var run = new TestRun(Test(Group("loop").Add(outer)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "outer", 25);
        AbortAfter(run, "inner", 100);
        await Execute(run);
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
        Assert.True(run.OperatorAborted);
    }

    [Fact]
    public async Task A_progress_round_resets_the_consecutive_empty_count()
    {
        var attempt = 0;
        var group = Group("repeat").Add(Steps.Code("work", "work", _ => ++attempt % 9 == 0 ? StepOutcome.Pass() : StepOutcome.Unrated()));
        group.Repetition = Repetition.Endless;
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "repeat", 40);
        await Execute(run);
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Warning_reports_once_throttles_and_abort_still_runs_cleanup(bool progressAfterWarning)
    {
        var clock = new ThrottledClock();
        var loop = Group("warning"); loop.Repetition = Repetition.Endless;
        if (progressAfterWarning)
        {
            var count = 0;
            loop.Add(Steps.Code("occasionally", "occasionally", _ => ++count == 12 ? StepOutcome.Pass() : StepOutcome.Unrated()));
        }
        loop.ExitGroup = Group("exit").Add(Steps.Rate("cleanup", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(loop)), new TestRunOptions
            { Clock = clock, LoopWatchdog = new(Runden: 10, Reaktion: LoopWatchdogReaction.Warnung) });
        clock.OnDelay = () => { if (clock.Delays == 3) run.RequestAbort(); };
        AbortAfter(run, "warning", 25);
        await Execute(run);
        Assert.Single(run.Events.OfType<Diagnostic>(), IsWatchdog);
        Assert.Equal(3, clock.Delays);
        Assert.Equal(progressAfterWarning ? 14 : 13, run.GroupResult("warning").Iterations);
        Assert.Single(run.Steps("cleanup"));
        Assert.True(run.OperatorAborted);
    }

    [Fact]
    public async Task New_manual_measurement_points_count_without_devices_ratings_or_elapsed_clock()
    {
        var point = BlockCatalog.Default.Create(TraceBlocks.Point, "point", parameters: new Dictionary<string, string>
            { ["Werte"] = "5", ["Zeit"] = "t" });
        var samples = Group("samples").Add(Steps.Code("time", "time", ctx =>
            { ctx.Set("t", (long)ctx.Get("t") + 1); return StepOutcome.Unrated(); }), point);
        samples.Repetition = Repetition.Endless;
        var container = Group("container").Var("t", VarType.Int, 0).Add(
            BlockCatalog.Default.Create(TraceBlocks.Start, "start", parameters: new Dictionary<string, string>
            { [TraceBlocks.EvaluationParameter] = TraceBlocks.FormulaBand, [TraceBlocks.LowerFormulaParameter] = "0", [TraceBlocks.UpperFormulaParameter] = "10" }), samples);
        var run = new TestRun(Test(Group("loop").Add(container)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "samples", 25);
        await Execute(run);
        Assert.All(run.Steps("point"), s => Assert.Equal(ResultRating.NResult, s.Rating));
        Assert.Equal(24, run.Steps("point").Count());
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    private static async Task<RunStatus> Execute(TestRun run)
    {
        var task = run.RunAsync();
        try { return await task.WaitAsync(TimeSpan.FromSeconds(60)); }
        finally
        {
            if (!task.IsCompleted) { run.RequestAbort(); await task.WaitAsync(TimeSpan.FromSeconds(10)); }
        }
    }
    private static void AbortAfter(TestRun run, string id, int iteration) => run.EventRaised += item =>
    { if (item is GroupIterationStarted started && started.NodeId == id && started.GroupIteration == iteration) run.RequestAbort(); };

    [Theory]
    [InlineData("done", true)]
    [InlineData("missing", false)]
    public async Task Condition_snapshots_name_stuck_variables_and_leave_missing_variable_errors_to_expression_validation(string expression, bool defined)
    {
        var group = Group("condition");
        if (defined) group.Var("done", VarType.Bool, false);
        group.Repetition = new(RepeatMode.Until, Expression: expression);
        var run = new TestRun(Test(Group("loop").Add(group)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "condition", 25);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        if (defined) Assert.Contains("done", Assert.Single(run.Events.OfType<Diagnostic>(), IsWatchdog).Message);
        else Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    [Fact]
    public async Task Error_in_exit_phase_ends_that_repetition_and_preserves_following_exit_steps()
    {
        var empty = Group("empty"); empty.Repetition = Repetition.Endless;
        var dut = Group("dut").Var("Kennung", VarType.String, "DUT-1"); dut.IsDutRun = true;
        dut.ExitGroup = Group("exit").Add(empty, Steps.Rate("safe-state", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(dut)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "empty", 25);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.False(result.OperatorAbort);
        Assert.Single(run.Steps("safe-state"));
        Assert.Equal(10, run.GroupResult("empty").Iterations);
    }

    [Fact]
    public async Task Nested_watchdog_errors_do_not_mask_empty_outer_loops_as_real_work()
    {
        var inner = Group("inner"); inner.Repetition = Repetition.Endless;
        var outer = Group("outer").Add(inner); outer.Repetition = Repetition.Endless;
        var run = new TestRun(Test(Group("loop").Add(outer)), new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "outer", 25);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.False(result.OperatorAbort);
        Assert.Equal(10, run.GroupResult("outer").Iterations);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Graphical_block_watchdog_errors_do_not_mask_empty_outer_loops(bool inExit)
    {
        var inner = Group("inner"); inner.Repetition = Repetition.Endless;
        var call = new StepDefinition("call", "call", new GroupBlockAction("block", new Dictionary<string, string>(), new Dictionary<string, string>()));
        var outer = Group("outer").Add(call); outer.Repetition = Repetition.Endless;
        var container = Group("container");
        if (inExit) container.ExitGroup = Group("exit").Add(outer, Steps.Rate("safe", ResultRating.Pass));
        else container.Add(outer);
        var definition = Test(Group("loop").Add(container));
        definition.GroupLibrary.Add(new("block", "block", inner));
        var run = new TestRun(definition, new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "outer", 25);
        var result = await Execute(run);
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.False(result.OperatorAbort);
        Assert.Equal(10, run.GroupResult("outer").Iterations);
        if (inExit) Assert.Single(run.Steps("safe"));
    }

    [Theory]
    [InlineData(ResultRating.Pass)]
    [InlineData(ResultRating.Fail)]
    [InlineData(ResultRating.Error)]
    public async Task Actual_ratings_inside_graphical_blocks_still_count_as_progress(ResultRating rating)
    {
        var body = Group("body").Add(Steps.Rate("rated", rating));
        var call = new StepDefinition("call", "call", new GroupBlockAction("block", new Dictionary<string, string>(), new Dictionary<string, string>()));
        var outer = Group("outer").Add(call); outer.Repetition = Repetition.Endless;
        var definition = Test(Group("loop").Add(outer));
        definition.GroupLibrary.Add(new("block", "block", body));
        var run = new TestRun(definition, new TestRunOptions { Clock = new VirtualClock(), LoopWatchdog = Limit() });
        AbortAfter(run, "outer", 25);
        await Execute(run);
        Assert.Equal(24, run.Steps("rated").Count());
        Assert.DoesNotContain(run.Events.OfType<Diagnostic>(), IsWatchdog);
    }

    private sealed class Answers : IOperatorInterface
    {
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken cancellationToken) => Task.FromResult<object?>(true);
    }
    private sealed class ThrottledClock : IClock
    {
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch;
        public int Delays { get; private set; }
        public Action? OnDelay { get; set; }
        public Task Delay(TimeSpan duration, CancellationToken cancellationToken)
        {
            Assert.Equal(TimeSpan.FromMilliseconds(10), duration);
            Delays++; Now += duration; OnDelay?.Invoke(); cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
