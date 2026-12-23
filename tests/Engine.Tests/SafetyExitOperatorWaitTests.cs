using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class SafetyExitOperatorWaitTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }

    private sealed class Fixture : IDisposable
    {
        public Clock Clock { get; } = new();
        public QueueDispatcher Ui { get; } = new();
        public StationViewModel Station { get; }
        public TestRun Run { get; }
        public HardwareAccessJournal Journal { get; } = new(new ResourceManager());
        public List<SafetyWatchdogTrip> Trips { get; } = [];
        public SafetyWatchdog Watchdog { get; }
        public TaskCompletionSource EnteredHang { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseHang { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Fixture(bool parallel = false, IOperatorInterface? host = null, bool hangAfterDialog = true)
        {
            var abort = new StepDefinition("abort", "Abort", new DelegateAction(_ =>
            {
                Run!.RequestAbort();
                Clock.Advance(3);
                return Task.FromResult(StepOutcome.Pass());
            }));
            var prompt = BlockCatalog.Default.Create(BlockCatalog.Operator, "confirm");
            var exit = Group("fin").Add(prompt);
            if (hangAfterDialog)
                exit.Add(new StepDefinition("hang", "Hang", new DelegateAction(async _ =>
                {
                    EnteredHang.TrySetResult();
                    await ReleaseHang.Task;
                    return StepOutcome.Pass();
                })));
            exit.Parallel = parallel;
            var definition = Test(Group("loop").Add(abort), finalization: exit);
            Station = new StationViewModel("A", () => new TestProject(definition), new ResourceManager(), ui: Ui);
            Run = new TestRun(definition, new() { SafetyTimeProvider = Clock, Operator = host ?? Station, AccessJournal = Journal });
            Watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => Run.IsExecuting ? [SafetyRunSnapshot.FromRun(Run)] : [], Trips.Add, Clock);
        }
        public async Task PresentNativeDialog()
        {
            await Ui.Until(() => Station.ActiveContent?.IsAwaiting == true, "nativer Werkerdialog");
        }
        public void Tick(double elapsed = 0) { Clock.Advance(elapsed); Watchdog.Check(); }
        public void Dispose() => Watchdog.Dispose();
    }

    [Fact]
    public async Task PresentedNativeDialogDoesNotConsumeAbortBudgetButFollowingHungStepDoes()
    {
        using var f = new Fixture();
        var executing = f.Run.RunAsync();
        try
        {
            await f.PresentNativeDialog();
            Assert.NotNull(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(90);
            Assert.Empty(f.Trips);
            f.Station.ActiveContent!.Confirm();
            await f.EnteredHang.Task.Within();
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(26.99);
            Assert.Empty(f.Trips);
            f.Tick(.01);
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
        }
        finally { f.Station.ActiveContent?.Confirm(); f.ReleaseHang.TrySetResult(); await executing.Within(); }
    }

    [Fact]
    public async Task NotAusFencesRunImmediatelyEvenWithPendingNativeDialog()
    {
        using var f = new Fixture();
        var executing = f.Run.RunAsync();
        try
        {
            await f.PresentNativeDialog();
            f.Tick(); f.Tick(90);
            Assert.Empty(f.Trips);
            Assert.NotNull(f.Run.PendingExitOperatorWaitId);
            Assert.True(f.Run.EmergencyStop(new(EmergencyTrigger.Manual, DateTimeOffset.UtcNow, "A", "Not-Aus")));
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            Assert.Equal(ResultRating.Error, (await executing.Within()).Rating);
            Assert.True(f.Run.IsEmergencyStopped);
            Assert.Empty(f.Run.Steps("hang"));
        }
        finally { f.Station.ActiveContent?.Confirm(); f.ReleaseHang.TrySetResult(); await executing.Within(); }
    }

    [Fact]
    public async Task DialogEventWithoutActualPresentationDoesNotPauseDeadline()
    {
        using var f = new Fixture(hangAfterDialog: false);
        var executing = f.Run.RunAsync();
        try
        {
            await f.Run.WaitFor<OperatorContentShown>();
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(27);
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
        }
        finally { f.Run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Testende")); await executing.Within(); }
    }

    [Fact]
    public async Task ParallelExitCannotHideBlockedSiblingBehindDialog()
    {
        using var f = new Fixture(parallel: true);
        var executing = f.Run.RunAsync();
        try
        {
            await f.PresentNativeDialog(); await f.EnteredHang.Task.Within();
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(27);
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
        }
        finally { f.Station.ActiveContent?.Confirm(); f.ReleaseHang.TrySetResult(); await executing.Within(); }
    }

    [Fact]
    public async Task AnOpenDeviceAccessPreventsTheExitDialogExemption()
    {
        using var f = new Fixture(hangAfterDialog: false);
        var executing = f.Run.RunAsync();
        try
        {
            await f.PresentNativeDialog();
            Assert.NotNull(f.Run.PendingExitOperatorWaitId);
            using var access = f.Journal.Begin(f.Run.RunId, "A", new ResourceBinding("device", new SimulationAdapter(), "OUT", false), "WRITE");
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(27);
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
        }
        finally { f.Station.ActiveContent?.Confirm(); await executing.Within(); }
    }

    private sealed class ReusedDisplayHost : IOperatorInterface
    {
        private readonly System.Threading.Channels.Channel<(string DisplayId, TaskCompletionSource<object?> Answer)> _requests =
            System.Threading.Channels.Channel.CreateUnbounded<(string, TaskCompletionSource<object?>)>();
        public Task<(string DisplayId, TaskCompletionSource<object?> Answer)> Next() => _requests.Reader.ReadAsync().AsTask();
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token) => throw new InvalidOperationException("Expected tracked prompt");
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token, Action<Task> presented)
        {
            var repeatedDisplay = prompt with { DisplayId = "same-logical-display" };
            var answer = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            presented(answer.Task);
            _requests.Writer.TryWrite((repeatedDisplay.DisplayId, answer));
            return answer.Task.WaitAsync(token);
        }
    }

    [Fact]
    public async Task ReusedDisplayIdentityCannotHideActiveWorkBetweenActualAnswerTasks()
    {
        var clock = new Clock();
        var host = new ReusedDisplayHost();
        TestRun? run = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var abort = new StepDefinition("abort", "Abort", new DelegateAction(_ =>
        {
            run!.RequestAbort(); clock.Advance(10); return Task.FromResult(StepOutcome.Pass());
        }));
        var round = 0;
        var work = new StepDefinition("work", "Work", new DelegateAction(async _ =>
        {
            if (++round == 1) clock.Advance(10); // No watchdog sample while the intervening work runs.
            else { entered.TrySetResult(); await release.Task; }
            return StepOutcome.Pass();
        }));
        var repeated = Group("repeat").Add(BlockCatalog.Default.Create(BlockCatalog.Operator, "same-step"), work);
        repeated.Repetition = Repetition.Times(2);
        run = new TestRun(Test(Group("loop").Add(abort), finalization: Group("fin").Add(repeated)),
            new() { SafetyTimeProvider = clock, Operator = host });
        var trips = new List<SafetyWatchdogTrip>();
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => [SafetyRunSnapshot.FromRun(run)], trips.Add, clock);
        var executing = run.RunAsync();
        try
        {
            var first = await host.Next().Within();
            var firstId = run.PendingExitOperatorWaitId;
            Assert.NotNull(firstId);
            watchdog.Check(); clock.Advance(90); watchdog.Check();
            first.Answer.TrySetResult(true);
            var second = await host.Next().Within();
            Assert.Equal(first.DisplayId, second.DisplayId);
            Assert.NotNull(run.PendingExitOperatorWaitId);
            Assert.NotEqual(firstId, run.PendingExitOperatorWaitId);
            watchdog.Check(); clock.Advance(90); watchdog.Check();
            Assert.Empty(trips);
            second.Answer.TrySetResult(true);
            await entered.Task.Within(); watchdog.Check();
            clock.Advance(9.99); watchdog.Check(); Assert.Empty(trips);
            clock.Advance(.01); watchdog.Check();
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(trips).Cause.Message);
        }
        finally
        {
            release.TrySetResult();
            if (!executing.IsCompleted) run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Testende"));
            await executing.Within();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetainedHtmlProgramDoesNotHideNativeExitDialogAfterAbort(bool abortBeforePrompt)
    {
        var ui = new QueueDispatcher();
        var loop = Group("loop");
        if (abortBeforePrompt)
            loop.Add(BlockCatalog.Default.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" }));
        var definition = Test(loop, finalization: Group("fin").Add(BlockCatalog.Default.Create(BlockCatalog.Operator, "confirm")));
        definition.OperatorViews.Add(new("view", [new("index.html", [])]));
        definition.ProgramOperatorView = "view";
        var station = new StationViewModel("A", () => new TestProject(definition), new ResourceManager(), ui: ui, operatorViewRuntimeAvailable: () => true);
        var executing = station.StartSimulationAsync();
        try
        {
            await ui.Until(() => station.CurrentHtmlOperatorView is not null, "HTML-Programm geöffnet");
            if (!abortBeforePrompt)
            {
                await ui.Until(() => station.ActiveContent?.IsAwaiting == true, "HTML-Finalization-Prompt");
                Assert.False(station.IsAborting);
                Assert.Null(station.Run!.PendingExitOperatorWaitId);
            }
            station.RequestAbort();
            await ui.Until(() => station.IsAborting && station.ActiveContent?.IsAwaiting == true && station.Run?.PendingExitOperatorWaitId is not null,
                "nativer Exit-Prompt während Abbruch");
            Assert.NotNull(station.CurrentHtmlOperatorView); // definition retained; overlay returns to native view
            station.ActiveContent!.Confirm();
            Assert.Null(station.Run!.PendingExitOperatorWaitId);
            await ui.Until(() => executing.IsCompleted, "Exit abgeschlossen");
            await executing.Within();
        }
        finally
        {
            if (!executing.IsCompleted)
            {
                station.Run?.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Testende"));
                await ui.Until(() => executing.IsCompleted, "Notabschaltung abgeschlossen");
            }
        }
    }

    private sealed class IgnoringCancellationHost : IOperatorInterface
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<object?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token) => throw new InvalidOperationException("Expected tracked prompt");
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token, Action<Task> presented)
        {
            presented(Answer.Task); Entered.TrySetResult(); return Answer.Task;
        }
    }

    [Fact]
    public async Task RepeatedAbortEndsExemptionEvenIfDialogHostIgnoresCancellation()
    {
        var host = new IgnoringCancellationHost();
        using var f = new Fixture(host: host, hangAfterDialog: false);
        var executing = f.Run.RunAsync();
        try
        {
            await host.Entered.Task.Within();
            f.Tick(); f.Tick(90);
            Assert.NotNull(f.Run.PendingExitOperatorWaitId);
            f.Run.RequestAbort();
            Assert.Null(f.Run.PendingExitOperatorWaitId);
            f.Tick(); f.Tick(26.99);
            Assert.Empty(f.Trips);
            f.Tick(.01);
            Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
        }
        finally { host.Answer.TrySetResult(true); await executing.Within(); }
    }
}
