using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Presentation;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class SafetyRunTests
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks = TimeSpan.TicksPerSecond;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    [Fact]
    public async Task ExitStepsDoNotAdvanceRegularCounterAndAbortDeadlineRemainsFirstClick()
    {
        var clock = new Clock();
        TestRun? run = null;
        var first = new StepDefinition("first", "first", new DelegateAction(_ =>
        {
            Assert.Equal(1, run!.RegularStepStarts);
            Assert.Equal("first", run.SafetyStack.Last().NodeId);
            clock.Ticks += TimeSpan.TicksPerSecond;
            run.RequestAbort();
            clock.Ticks += TimeSpan.TicksPerSecond * 4;
            run.ReportOperatorAbort();
            return Task.FromResult(StepOutcome.Pass());
        }));
        var exit = new StepDefinition("exit", "exit", new DelegateAction(_ =>
        {
            Assert.Equal(1, run!.RegularStepStarts);
            Assert.True(run.SafetyStack.Last().IsExit);
            var snapshot = SafetyRunSnapshot.FromRun(run);
            Assert.Equal(TimeSpan.FromSeconds(4), snapshot.AbortElapsed);
            Assert.Null(snapshot.LastRegularStartAfterAbort);
            return Task.FromResult(StepOutcome.Pass());
        }));
        run = new TestRun(Test(Group("loop").Add(first), finalization: Group("fin").Add(exit)), new() { SafetyTimeProvider = clock });
        Assert.False(SafetyRunSnapshot.FromRun(run).Paused);
        Assert.Null(SafetyRunSnapshot.FromRun(run).AbortElapsed);
        await run.RunAsync();
        Assert.Equal(1, run.RegularStepStarts);
        Assert.Empty(run.SafetyStack);
    }

    [Fact]
    public async Task TargetedRegularStepAfterAbortIsVisibleWithoutUiEvents()
    {
        var clock = new Clock();
        var run = new TestRun(Test(Group("loop").Add(Steps.Rate("step", ResultRating.Pass))),
            new() { SafetyTimeProvider = clock });
        run.ReportOperatorAbort();
        clock.Ticks += 4 * TimeSpan.TicksPerSecond;
        await run.ExecuteStepTargetedAsync("step");
        Assert.Equal(1, run.RegularStepStarts);
        Assert.Equal(TimeSpan.FromSeconds(4), SafetyRunSnapshot.FromRun(run).LastRegularStartAfterAbort);
    }

    [Fact]
    public async Task DebugPauseIsExcludedFromAbortTimeIncludingAbortWhilePaused()
    {
        var clock = new Clock();
        var debugger = new DebugController();
        debugger.SetBreakpoint("pause");
        var run = new TestRun(Test(Group("loop").Add(Steps.Rate("pause", ResultRating.Pass))),
            new() { SafetyTimeProvider = clock, Debugger = debugger });
        var paused = run.WaitFor<Paused>();
        var running = run.RunAsync();
        await paused.WaitAsync(TimeSpan.FromSeconds(2));
        try
        {
            Assert.True(SafetyRunSnapshot.FromRun(run).Paused);
            run.ReportOperatorAbort();
            clock.Ticks += 100 * TimeSpan.TicksPerSecond;
            Assert.Equal(TimeSpan.FromSeconds(100), debugger.SafetyPauseDuration);
            Assert.Equal(TimeSpan.Zero, run.OperatorAbortElapsed);
        }
        finally { run.RequestAbort(); await running.WaitAsync(TimeSpan.FromSeconds(2)); }
        Assert.False(debugger.IsSafetyPaused);
        clock.Ticks += 4 * TimeSpan.TicksPerSecond;
        Assert.Equal(TimeSpan.FromSeconds(4), run.OperatorAbortElapsed);
    }

    [Fact]
    public void JournalOpenSnapshotRetainsStartUntilAccessEnds()
    {
        var journal = new HardwareAccessJournal(new ResourceManager());
        var adapter = new SimulationAdapter();
        var binding = new ResourceBinding("Quelle", adapter, "OUT", false);
        using var access = journal.Begin("run", "A", binding, "WRITE");
        var snapshot = journal.Open;
        var entry = Assert.Single(snapshot);
        Assert.Null(entry.End);
        Assert.Equal("WRITE", entry.Operation);
        access.Dispose();
        Assert.Empty(journal.Open);
        Assert.Single(snapshot);
    }
}
