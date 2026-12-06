using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence.Results;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class EmergencyRunTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Synchronously_blocked_execution_detaches_before_the_step_returns_its_task(bool targeted)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var step = new StepDefinition("hang", "hang", new DelegateAction(_ =>
        {
            entered.Set(); release.Wait(); exited.Set();
            return Task.FromResult(StepOutcome.Pass());
        }));
        var run = new TestRun(Test(Group("loop").Add(step)));
        var running = Task.Run(async () => targeted
            ? (await run.ExecuteStepTargetedAsync("hang")).Rating
            : (await run.RunAsync()).Rating);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Synchron blockiert"));
            Assert.Equal(ResultRating.Error, await running.WaitAsync(TimeSpan.FromSeconds(1)));
            Assert.False(release.IsSet);
        }
        finally { release.Set(); Assert.True(exited.Wait(TimeSpan.FromSeconds(2))); }
    }

    [Fact]
    public async Task Emergency_releases_a_debug_pause_without_running_the_next_step()
    {
        var debugger = new DebugController();
        debugger.SetBreakpoint("pause", "Entwickler");
        var run = new TestRun(Test(Group("loop").Add(Steps.Rate("pause", ResultRating.Pass), Steps.Rate("forbidden", ResultRating.Pass))),
            new() { Debugger = debugger });
        var paused = run.WaitFor<Paused>();
        var running = run.RunAsync();
        await paused.WaitAsync(TimeSpan.FromSeconds(2));
        run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Debugpause"));
        Assert.Equal(ResultRating.Error, (await running.WaitAsync(TimeSpan.FromSeconds(1))).Rating);
        Assert.Contains(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Notabschaltung"));
        Assert.DoesNotContain(run.Events.OfType<StepStarted>(), item => item.NodeId == "forbidden");
    }

    [Fact]
    public async Task Watchdog_cancels_an_active_exit_and_never_starts_an_outer_exit()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inner = Group("inner").Add(Steps.Rate("body", ResultRating.Pass));
        inner.ExitGroup = Group("inner-exit").Add(new StepDefinition("exit-wait", "exit-wait", new DelegateAction(async context =>
        {
            entered.TrySetResult();
            try { await Task.Delay(System.Threading.Timeout.Infinite, context.CancellationToken); }
            finally { stopped.TrySetResult(); }
            return StepOutcome.Pass();
        })));
        var outer = Group("outer").Add(inner);
        outer.ExitGroup = Group("outer-exit").Add(Steps.Rate("forbidden", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(outer)));
        var running = run.RunAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        run.EmergencyStop(new(EmergencyTrigger.Watchdog, DateTimeOffset.UtcNow, "A", "Exit hängt"));
        Assert.False((await running.WaitAsync(TimeSpan.FromSeconds(1))).OperatorAbort);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(run.Events.OfType<StepStarted>(), item => item.NodeId == "forbidden");
    }

    [Fact]
    public async Task Completed_run_callbacks_remain_fenced_after_registry_acknowledgement()
    {
        IStepContext? saved = null;
        var adapter = new SimulationAdapter();
        var registry = new EmergencyRunRegistry();
        var run = new TestRun(Test(Group("loop").Add(new StepDefinition("capture", "capture", new DelegateAction(context =>
        { saved = context; return Task.FromResult(StepOutcome.Pass()); })))),
            new() { Hardware = new HardwareRegistry().Bind("OUT", adapter, "OUT"), EmergencyRegistry = registry });
        await run.RunAsync();
        var cause = new EmergencyCause(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Neue Epoche");
        Assert.Empty(registry.FenceAll(cause));
        registry.Acknowledge(cause);
        await Assert.ThrowsAsync<EmergencyStopException>(() => saved!.WriteAsync("OUT", 1));
        Assert.Null(adapter.GetOutput("OUT"));
    }

    [Fact]
    public async Task Revocation_rejects_pending_and_future_reservations_without_releasing_another_owner()
    {
        var resources = new ResourceManager();
        using var owner = await resources.AcquireAsync(new("owner", "owner-scope", ["R"]), null, default);
        var waiting = resources.AcquireAsync(new("zombie", "waiting", ["R"]), null, default);
        resources.ReleaseRun("zombie");
        await Assert.ThrowsAsync<EmergencyStopException>(() => waiting);
        await Assert.ThrowsAsync<EmergencyStopException>(() => resources.AcquireAsync(new("zombie", "again", ["R"]), null, default));
        Assert.True(resources.IsHeldBy("R", "owner"));
        resources.ReleaseRun("owner");
        using var next = await resources.AcquireAsync(new("next", "next-scope", ["R"]), null, default);
        owner.Dispose();
        Assert.True(resources.IsHeldBy("R", "next"));
    }

    [Theory]
    [InlineData(EmergencyTrigger.Test, false)]
    [InlineData(EmergencyTrigger.Manual, true)]
    [InlineData(EmergencyTrigger.Escape, true)]
    public async Task Hanging_run_detaches_with_error_and_rejects_late_hardware_callbacks(EmergencyTrigger trigger, bool operatorAbort)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new StepDefinition("zombie", "zombie", new DelegateAction(async context =>
        {
            entered.SetResult();
            await release.Task;
            try { await context.WriteAsync("OUT", 1); late.SetResult(null); }
            catch (Exception ex) { late.SetResult(ex); }
            return StepOutcome.Pass();
        }));
        var dut = Group("dut").Add(step); dut.IsDutRun = true; dut.Var("Kennung", VarType.String, "DUT-1");
        dut.ExitGroup = Group("exit").Add(Steps.Rate("exit-step", ResultRating.Pass));
        var run = new TestRun(Test(Group("loop").Add(dut)));
        var recorder = new ResultRecorder(run);
        var results = new List<ResultRun>(); recorder.RunRecorded += results.Add;
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var cause = new EmergencyCause(trigger, DateTimeOffset.UtcNow, "A", "Fixture");
            Assert.True(run.EmergencyStop(cause));
            Assert.False(run.EmergencyStop(cause));
            var status = await running.WaitAsync(TimeSpan.FromSeconds(1));
            Assert.Equal(ResultRating.Error, status.Rating);
            Assert.Equal(operatorAbort, status.OperatorAbort);
            Assert.Equal(EngineState.Completed, run.State);
            Assert.Single(results);
            Assert.Contains(run.Events.OfType<Diagnostic>(), item => item.Message.Contains("Notabschaltung"));
            release.TrySetResult();
            Assert.IsType<EmergencyStopException>(await late.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.DoesNotContain(run.Events.OfType<StepStarted>(), item => item.NodeId == "exit-step");
            Assert.Single(results);
        }
        finally { release.TrySetResult(); }
    }
}
