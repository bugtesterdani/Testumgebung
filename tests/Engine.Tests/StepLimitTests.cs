using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Code;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class StepLimitTests
{
    private static StepDefinition Limited(string id, Func<IStepContext, Task<StepOutcome>> work, string? limit = "2")
    {
        var step = new StepDefinition(id, id, new DelegateAction(work));
        if (limit is not null) step.Parameters[StepLimitOptions.Parameter] = limit;
        return step;
    }

    private static Task<StepOutcome> Wait(IStepContext context, double seconds)
        => WaitCore(context, seconds);
    private static async Task<StepOutcome> WaitCore(IStepContext context, double seconds)
    {
        await context.Clock.Delay(TimeSpan.FromSeconds(seconds), context.CancellationToken);
        return StepOutcome.Pass();
    }

    private static GroupDefinition Dut(StepDefinition step)
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "DUT").Add(step, Steps.Rate("after", ResultRating.Pass));
        dut.IsDutRun = true;
        dut.ExitGroup = Group("exit").Add(Steps.Rate("cleanup", ResultRating.Pass));
        return dut;
    }

    [Theory]
    [InlineData(null, 2, true)]
    [InlineData("2", 0, true)]
    [InlineData("0", 2, false)]
    [InlineData("12", 2, false)]
    [InlineData(null, 0, false)]
    public async Task Active_limit_uses_own_value_or_station_default_and_forces_dut_exit(string? own, double standard, bool expires)
    {
        var clock = new VirtualClock();
        var start = clock.Now;
        var step = Limited("work", context => Wait(context, 10), own);
        var run = new TestRun(Test(Group("loop").Add(Dut(step))), new() { Clock = clock, StepLimit = new(standard) });
        await run.RunAsync().Within();
        var result = Assert.Single(run.Steps("work"));
        Assert.Equal(expires ? ResultRating.Error : ResultRating.Pass, result.Rating);
        Assert.Equal(TimeSpan.FromSeconds(expires ? 2 : 10), result.Time - start);
        Assert.Equal(expires ? 0 : 1, run.Steps("after").Count());
        Assert.Single(run.Steps("cleanup"));
        Assert.False(result.Cancelled);
        Assert.Empty(run.StepLimits);
        if (expires) Assert.Contains("Zeitlimit von 2 s", result.Message);
    }

    private sealed class Monotonic : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }

    [Fact]
    public async Task Ignored_token_trips_watchdog_after_grace_and_not_before()
    {
        var clock = new VirtualClock(autoAdvance: false);
        var safety = new Monotonic();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = Limited("hang", async ctx =>
        {
            using var registration = ctx.CancellationToken.Register(() => cancellation.TrySetResult());
            entered.TrySetResult(ctx.CancellationToken);
            await release.Task;
            return StepOutcome.Pass();
        });
        var run = new TestRun(Test(Group("loop").Add(Dut(step))), new() { Clock = clock, SafetyTimeProvider = safety });
        var trips = new List<SafetyWatchdogTrip>();
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => [SafetyRunSnapshot.FromRun(run)], trips.Add, safety, [new StepLimitWatchdogRule()]);
        var executing = run.RunAsync();
        try
        {
            var token = await entered.Task.Within();
            safety.Advance(2); clock.Advance(TimeSpan.FromSeconds(2));
            await cancellation.Task.Within();
            Assert.True(token.IsCancellationRequested);
            Assert.Empty(run.Steps("hang"));
            watchdog.Check(); safety.Advance(2.9); watchdog.Check();
            Assert.Empty(trips);
            safety.Advance(0.1); watchdog.Check(); watchdog.Check();
            var trip = Assert.Single(trips);
            Assert.Contains("Schritt hang", trip.Cause.Message);
            Assert.Equal(run.Options.StationName, trip.Cause.Station);
        }
        finally { release.TrySetResult(); await executing.Within(); }
        Assert.Equal(ResultRating.Error, Assert.Single(run.Steps("hang")).Rating);
        Assert.Single(run.Steps("cleanup"));
    }

    private sealed class Operator(VirtualClock clock) : IOperatorInterface
    {
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token)
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            return Task.FromResult<object?>(true);
        }
    }

    [Fact]
    public async Task Operator_dialog_and_debug_pause_do_not_count_as_active_time()
    {
        var clock = new VirtualClock();
        var debugger = new DebugController();
        debugger.SetBreakpoint("pause");
        debugger.Paused += _ => { clock.Advance(TimeSpan.FromSeconds(30)); debugger.Continue(); };
        var step = Limited("dialog", async ctx =>
        {
            await ctx.Clock.Delay(TimeSpan.FromSeconds(1), ctx.CancellationToken);
            await ctx.AskOperatorAsync(new(OperatorPromptKind.Instruction, "OK?"));
            return await Wait(ctx, 3);
        }, "5");
        var run = new TestRun(Test(Group("loop").Add(Steps.Rate("pause", ResultRating.Pass), step)),
            new() { Clock = clock, Operator = new Operator(clock), Debugger = debugger });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("dialog")).Rating);
        Assert.Empty(run.StepLimits);
    }

    [Fact]
    public async Task Code_debug_pause_inside_active_step_is_excluded()
    {
        var clock = new VirtualClock();
        var debugger = new DebugController();
        debugger.SetCodeBreakpoint("code", 1);
        debugger.CodeLinePaused += _ => { clock.Advance(TimeSpan.FromSeconds(30)); debugger.CodeContinue(); };
        var step = Limited("code", async ctx =>
        {
            await ctx.Clock.Delay(TimeSpan.FromSeconds(1), ctx.CancellationToken);
            await ctx.CodeDebugAsync(new(1, "line", new Dictionary<string, object?>()), CodeDebugCapability.FullLineStepping);
            return await Wait(ctx, 3);
        }, "5");
        var run = new TestRun(Test(Group("loop").Add(step)), new() { Clock = clock, Debugger = debugger });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("code")).Rating);
    }

    [Fact]
    public void Serializer_omits_unset_parameter_and_preserves_explicit_zero()
    {
        var step = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait");
        var project = new TestProject(Test(Group("loop").Add(step)));
        var serializer = new ProjectSerializer();
        step.Parameters.Remove(StepLimitOptions.Parameter);
        var before = serializer.Serialize(project);
        step.Parameters[StepLimitOptions.Parameter] = "";
        Assert.Equal(before, serializer.Serialize(project));
        Assert.Equal(before, serializer.Serialize(serializer.Deserialize(before)));
        // Preserve explicitly entered whitespace just like other editable parameters; it still inherits the standard.
        step.Parameters[StepLimitOptions.Parameter] = "  ";
        Assert.Equal(2, new StepLimitOptions(2).Resolve(step));
        Assert.Equal("  ", ((StepDefinition)serializer.Clone(project).Definition.Find("wait")!).Parameters[StepLimitOptions.Parameter]);
        step.Parameters[StepLimitOptions.Parameter] = "0";
        var explicitZero = serializer.Serialize(project);
        Assert.Contains(StepLimitOptions.Parameter, explicitZero);
        Assert.Equal(explicitZero, serializer.Serialize(serializer.Deserialize(explicitZero)));
    }

    [Fact]
    public async Task Diagnoses_are_written_for_both_limits_and_writer_failure_does_not_affect_run()
    {
        var registry = new EmergencyRunRegistry();
        var reports = new ConcurrentQueue<RunSafetyIncident>();
        var written = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<Exception>();
        var writer = new SafetyDiagnosisWriter("diagnose", errors.Enqueue, (path, json) =>
        {
            written.Enqueue(Path.GetFileName(path));
            Assert.Contains("Beispiel", json);
            if (path.Contains("schrittlimit")) throw new IOException("Test");
        });
        registry.SafetyIncident += reports.Enqueue;
        registry.SafetyIncident += writer.ScheduleIncident;
        var journal = new HardwareAccessJournal(new ResourceManager());
        var binding = new ResourceBinding("Quelle", new SimulationAdapter(), "OUT", false);
        var run = new TestRun(Test(Group("loop").Add(Limited("work", async ctx => { using var access = journal.Begin(ctx.RunId, "A", binding, "WRITE"); return await Wait(ctx, 10); }))), new() { Clock = new VirtualClock(), EmergencyRegistry = registry, AccessJournal = journal });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Error, Assert.Single(run.Steps("work")).Rating);
        var group = Group("empty"); group.Repetition = Repetition.Endless;
        var loop = new TestRun(Test(Group("loop").Add(group)), new() { Clock = new VirtualClock(), EmergencyRegistry = registry, LoopWatchdog = new(Runden: 10) });
        await loop.RunAsync().Within();
        Assert.Contains(reports, item => item.Kind == "schrittlimit" && item.Stack.Any(frame => frame.NodeId == "work") && item.OpenAccesses.Any(access => access.Resource == "Quelle"));
        Assert.Contains(reports, item => item.Kind == "schleifenwaechter" && item.Stack.Any(frame => frame.NodeId == "empty"));
        Assert.True(SpinWait.SpinUntil(() => written.Count == 2 && !errors.IsEmpty, TimeSpan.FromSeconds(5)));
        Assert.Contains(written, path => path.StartsWith("schrittlimit-"));
        Assert.Contains(written, path => path.StartsWith("schleifenwaechter-"));
        Assert.Contains(errors, error => error is IOException);
    }

    [Fact]
    public void Admin_station_default_can_be_saved_and_invalid_values_are_rejected()
    {
        var project = new TestProject(Test(Group("loop")));
        var coordinator = new StationCoordinator(StationSetup.Default(project), new ResourceManager());
        bool admin = false;
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false, canManage: () => admin);
        page.StepLimitStandard = "5";
        Assert.Equal("0", page.StepLimitStandard);
        admin = true;
        page.StepLimitStandard = "-1";
        page.Save();
        Assert.Equal(0, coordinator.Setup.Sicherheit.Schrittlimit.Standard);
        page.StepLimitStandard = "5";
        page.Save();
        Assert.Equal(5, coordinator.Setup.Sicherheit.Schrittlimit.Standard);
    }
    [Fact]
    public async Task System_clock_timer_cancels_cooperative_step_and_does_not_cancel_exit()
    {
        var step = Limited("real-time", ctx => Wait(ctx, 10), "0.05");
        var run = new TestRun(Test(Group("loop").Add(Dut(step))));
        await run.RunAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(ResultRating.Error, Assert.Single(run.Steps("real-time")).Rating);
        Assert.Single(run.Steps("cleanup"));
        Assert.Empty(run.StepLimits);
    }

    [Fact]
    public void Incident_writer_creates_both_json_files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-step-diagnostics-" + Guid.NewGuid().ToString("N"));
        try
        {
            var frame = new ExecutionFrame("s", "s", "Loop/s", 1, false, false, null);
            var writer = new SafetyDiagnosisWriter(directory, _ => { });
            var incident = new RunSafetyIncident("schrittlimit", DateTimeOffset.UtcNow, "limit", "s", "run", "A", "Beispiel", "1.0", [frame], []);
            writer.ScheduleIncident(incident);
            writer.ScheduleIncident(incident with { Kind = "schleifenwaechter" });
            Assert.True(SpinWait.SpinUntil(() => Directory.Exists(directory) && Directory.GetFiles(directory, "*.json").Length == 2 &&
                Directory.GetFiles(directory, "*.json").All(CompletedJsonFile), TimeSpan.FromSeconds(5)));
            Assert.Single(Directory.GetFiles(directory, "schrittlimit-*.json"));
            Assert.Single(Directory.GetFiles(directory, "schleifenwaechter-*.json"));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("unbekannt")]
    public void Invalid_step_limit_reports_configuration_error(string value)
    {
        var step = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { [StepLimitOptions.Parameter] = value });
        Assert.Contains(BlockCatalog.Default.Rebuild(step), error => error.Contains("Maximale Dauer"));
    }
    private static bool CompletedJsonFile(string file)
    {
        try
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            using var document = System.Text.Json.JsonDocument.Parse(stream);
            return document.RootElement.TryGetProperty("Incident", out _);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { return false; }
    }

    [Fact]
    public async Task Watchdog_escalation_detaches_ignored_step_via_pc_emergency_stop()
    {
        var clock = new VirtualClock(autoAdvance: false);
        var safety = new Monotonic();
        var coordinator = new StationCoordinator(new StationSetup(), new ResourceManager());
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = Limited("stuck", async ctx =>
        {
            using var registration = ctx.CancellationToken.Register(() => cancelled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            return StepOutcome.Pass();
        });
        var run = new TestRun(Test(Group("loop").Add(Dut(step))), new() { Clock = clock, SafetyTimeProvider = safety,
            EmergencyRegistry = coordinator.EmergencyRuns });
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => [SafetyRunSnapshot.FromRun(run)],
            trip => emergency.Trigger(trip.Cause), safety, [new StepLimitWatchdogRule()]);
        var executing = run.RunAsync();
        try
        {
            await entered.Task.Within();
            safety.Advance(2); clock.Advance(TimeSpan.FromSeconds(2));
            await cancelled.Task.Within();
            safety.Advance(3);
            watchdog.Check();
            Assert.True(emergency.IsActive);
            Assert.True(coordinator.EmergencyBlocked);
            Assert.Equal(ResultRating.Error, (await executing.Within()).Rating);
            Assert.Empty(run.Steps("cleanup"));
            Assert.Contains("Schritt stuck", emergency.Cause!.Message);
            await emergency.Completion!.Within();
        }
        finally { release.TrySetResult(); }
    }
    private static StepDefinition GroupCall(string id, string block, string? limit)
    {
        var parameters = new Dictionary<string, string> { ["Baustein"] = block };
        if (limit is not null) parameters[StepLimitOptions.Parameter] = limit;
        return BlockCatalog.Default.Create(BlockCatalog.GroupBlock, id, id, parameters);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("20")]
    public async Task Caller_deadline_cancels_nested_cooperative_virtual_wait_and_preserves_exits(string? innerLimit)
    {
        var clock = new VirtualClock();
        var start = clock.Now;
        var leaf = Limited("leaf", ctx => Wait(ctx, 10), innerLimit);
        var inner = Group("inner-body").Add(leaf, Steps.Rate("leaf-after", ResultRating.Pass));
        inner.ExitGroup = Group("inner-exit").Add(Steps.Rate("inner-cleanup", ResultRating.Pass));
        var outer = Group("outer-body").Add(GroupCall("inner-call", "inner", innerLimit), Steps.Rate("outer-after", ResultRating.Pass));
        outer.ExitGroup = Group("outer-exit").Add(Steps.Rate("outer-cleanup", ResultRating.Pass));
        var definition = Test(Group("loop").Add(Dut(GroupCall("outer-call", "outer", "2")), Steps.Rate("next-outside-dut", ResultRating.Pass)));
        definition.GroupLibrary.Add(new("inner", "Inner", inner));
        definition.GroupLibrary.Add(new("outer", "Outer", outer));
        var run = new TestRun(definition, new() { Clock = clock });
        await run.RunAsync().Within();

        var result = Assert.Single(run.Steps("outer-call"));
        Assert.Equal(ResultRating.Error, result.Rating);
        Assert.Contains("Zeitlimit von 2 s", result.Message);
        Assert.Equal(TimeSpan.FromSeconds(2), result.Time - start);
        Assert.True(Assert.Single(run.Steps("leaf")).Cancelled);
        Assert.Empty(run.Steps("leaf-after"));
        Assert.Empty(run.Steps("outer-after"));
        Assert.Empty(run.Steps("after"));
        Assert.Single(run.Steps("inner-cleanup"));
        Assert.Single(run.Steps("outer-cleanup"));
        Assert.Single(run.Steps("cleanup"));
        Assert.Single(run.Steps("next-outside-dut"));
        Assert.False(run.OperatorAborted);
        Assert.Empty(run.StepLimits);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData(null, true)]
    public async Task Operator_dialog_pauses_all_enclosing_callers_and_restarts_active_time(string? childLimit, bool expires)
    {
        var clock = new VirtualClock();
        var leaf = Limited("dialog-leaf", async ctx =>
        {
            await ctx.Clock.Delay(TimeSpan.FromSeconds(1), ctx.CancellationToken);
            await ctx.AskOperatorAsync(new(OperatorPromptKind.Instruction, "OK?"));
            return await Wait(ctx, expires ? 10 : 2);
        }, childLimit);
        var definition = Test(Group("loop").Add(Dut(GroupCall("outer-call", "outer", null))));
        definition.GroupLibrary.Add(new("inner", "Inner", Group("inner-body").Add(leaf)));
        definition.GroupLibrary.Add(new("outer", "Outer", Group("outer-body").Add(GroupCall("inner-call", "inner", null))));
        var run = new TestRun(definition, new() { Clock = clock, Operator = new Operator(clock), StepLimit = new(5) });
        await run.RunAsync().Within();
        Assert.Equal(expires ? ResultRating.Error : ResultRating.Pass, Assert.Single(run.Steps("outer-call")).Rating);
        Assert.False(run.OperatorAborted);
    }

    private sealed class WaitingOperator : IOperatorInterface
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<object?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token)
        {
            Entered.TrySetResult();
            return Answer.Task.WaitAsync(token);
        }
    }

    [Fact]
    public async Task Dialog_in_group_block_does_not_pause_unrelated_parallel_step()
    {
        var clock = new VirtualClock(autoAdvance: false);
        var op = new WaitingOperator();
        var leaf = Limited("dialog", async ctx => { await ctx.AskOperatorAsync(new(OperatorPromptKind.Instruction, "OK?")); return StepOutcome.Pass(); }, "0");
        var siblingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sibling = Limited("sibling", async ctx => { siblingStarted.TrySetResult(); return await Wait(ctx, 10); }, "2");
        var loop = Group("loop").Add(GroupCall("call", "block", "2"), sibling); loop.Parallel = true;
        var definition = Test(loop);
        definition.GroupLibrary.Add(new("block", "Block", Group("body").Add(leaf)));
        var run = new TestRun(definition, new() { Clock = clock, Operator = op });
        var executing = run.RunAsync();
        try
        {
            await op.Entered.Task.Within(); await siblingStarted.Task.Within();
            clock.Advance(TimeSpan.FromSeconds(3));
            var siblingResult = await run.WaitFor<StepCompleted>(item => item.NodeId == "sibling");
            Assert.Equal(ResultRating.Error, siblingResult.Rating);
            Assert.Null(Assert.Single(run.StepLimits, item => item.NodeId == "call").SinceCancellation);
            Assert.Empty(run.Steps("call"));
        }
        finally { op.Answer.TrySetResult(true); await executing.Within(); }
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("call")).Rating);
        Assert.False(run.OperatorAborted);
    }
    [Fact]
    public async Task Caller_deadline_passes_cancellation_to_nested_tokens_without_cancelling_surrounding_phase()
    {
        var clock = new VirtualClock(autoAdvance: false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var leaf = Limited("cooperative-leaf", async ctx =>
        {
            entered.TrySetResult();
            await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ctx.CancellationToken);
            return StepOutcome.Pass();
        }, "0");
        var body = Group("body").Add(leaf, Steps.Rate("forbidden", ResultRating.Pass));
        var definition = Test(Group("loop").Add(GroupCall("call", "block", "2"), Steps.Rate("following", ResultRating.Pass)));
        definition.GroupLibrary.Add(new("block", "Block", body));
        var run = new TestRun(definition, new() { Clock = clock });
        var executing = run.RunAsync();
        await entered.Task.Within();
        clock.Advance(TimeSpan.FromSeconds(2));
        await executing.Within();
        Assert.True(Assert.Single(run.Steps("cooperative-leaf")).Cancelled);
        Assert.Equal(ResultRating.Error, Assert.Single(run.Steps("call")).Rating);
        Assert.Empty(run.Steps("forbidden"));
        Assert.Single(run.Steps("following"));
        Assert.False(run.OperatorAborted);
    }
}
