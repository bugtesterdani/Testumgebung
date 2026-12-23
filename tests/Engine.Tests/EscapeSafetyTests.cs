using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Engine.Tests;

public sealed class EscapeSafetyTests
{
    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
        public void Advance(double seconds) => Ticks += TimeSpan.FromSeconds(seconds).Ticks;
    }
    private sealed class Source(Clock clock) : IEscapeKeySource
    {
        public EscapeKeySignal Signal { get; } = new(clock);
        public bool Foreground = true;
        public Action? AfterDrain;
        public EscapeKeySnapshot Read() => Signal.Read(Foreground);
        public IReadOnlyList<EscapeKeySnapshot> ReadCompleted()
        {
            var result = Signal.ReadCompleted(Foreground);
            var after = AfterDrain; AfterDrain = null; after?.Invoke();
            return result;
        }
    }
    private sealed class Dispatcher : IUiDispatcher
    {
        public ConcurrentQueue<Action> Work { get; } = new();
        public void Post(Action action) => throw new InvalidOperationException("Input required");
        public void PostInput(Action action) => Work.Enqueue(action);
        public void Answer() { while (Work.TryDequeue(out var answer)) answer(); }
    }
    private sealed class Fixture : IDisposable
    {
        public Clock Clock { get; } = new();
        public Dispatcher Dispatcher { get; } = new();
        public Source Source { get; }
        public List<SafetyWatchdogTrip> Trips { get; } = [];
        public IReadOnlyList<SafetyRunSnapshot> Runs = [];
        public SafetyWatchdog Watchdog { get; }
        public Fixture()
        {
            Source = new(Clock);
            Watchdog = new(Dispatcher, () => Runs, Trips.Add, Clock, escape: Source);
        }
        public void Tick(double seconds = 0) { Clock.Advance(seconds); Watchdog.Check(); }
        public void Dispose() => Watchdog.Dispose();
    }

    [Fact]
    public void ShortPressIsWorkerAbortOnceAndRepeatsDoNotRestartHold()
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyUp(true);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        signal.KeyDown(true); clock.Advance(.1); signal.KeyDown(true);
        Assert.Equal(0, signal.Read(true).Started);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        signal.KeyUp(true); signal.KeyUp(true);
        Assert.Equal(EscapeAction.WorkerAbort, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        Assert.Single(signal.ReadCompleted(true));
        Assert.Empty(signal.ReadCompleted(true));
    }

    [Fact]
    public void HeldTwoSecondsTriggersOnlyOnce()
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyDown(true); clock.Advance(1.999);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        clock.Advance(.001);
        var result = state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero);
        Assert.Equal(EscapeAction.Emergency, result.Action);
        Assert.Equal("ESC 2 s gehalten", result.Message);
        signal.KeyUp(true);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        signal.KeyDown(true); signal.KeyUp(true);
        Assert.Equal(EscapeAction.WorkerAbort, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ForegroundLossOrForeignInitialPressNeverTriggers(bool startedHere, bool foreground)
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyDown(startedHere); clock.Advance(3);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(foreground), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)).Action);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)).Action);
    }

    [Fact]
    public void RepeatOrReleaseOutsideApplicationInvalidatesGesture()
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyDown(true); signal.KeyDown(false); signal.KeyDown(true); clock.Advance(3);
        Assert.False(signal.Read(true).Eligible);
        Assert.Equal(EscapeAction.None, state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.Zero).Action);
        signal.KeyUp(true); signal.KeyDown(true); signal.KeyUp(false);
        Assert.False(signal.Read(true).Eligible);
    }

    [Theory]
    [InlineData(1, EscapeAction.WorkerAbort)]
    [InlineData(1.001, EscapeAction.Emergency)]
    public void CompletedShortPressUsesProbeAgeAtPress(double wait, EscapeAction expected)
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyDown(true); clock.Advance(.1); signal.KeyUp(true);
        Assert.Equal(expected, state.Evaluate(signal.Read(true), TimeSpan.FromSeconds(wait), TimeSpan.FromSeconds(5)).Action);
    }

    [Fact]
    public void HeldPressEscalatesWhenInputStopsRespondingBeforeTwoSeconds()
    {
        var clock = new Clock(); var signal = new EscapeKeySignal(clock); var state = new EscapeSafetyStateMachine(clock);
        signal.KeyDown(true); clock.Advance(1.2);
        Assert.Equal("ESC bei blockierter Oberfläche", state.Evaluate(signal.Read(true), TimeSpan.Zero, TimeSpan.FromSeconds(1.1)).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualHoldWorksIdleAndDuringDebugPause(bool paused)
    {
        using var f = new Fixture();
        if (paused) f.Runs = [new("run", "A", true, new())];
        f.Tick(); f.Dispatcher.Answer(); f.Source.Signal.KeyDown(true);
        f.Tick(2); f.Tick(2);
        var trip = Assert.Single(f.Trips);
        Assert.Equal(EmergencyTrigger.Escape, trip.Cause.Trigger);
        Assert.True(trip.Cause.OperatorInitiated);
        Assert.Equal("ESC 2 s gehalten", trip.Cause.Message);
    }

    [Fact]
    public void HeldEscapeTriggersNotAusEvenDuringIntentionalExitDialog()
    {
        using var f = new Fixture();
        f.Runs = [new("run", "A", false, new(), TimeSpan.FromSeconds(3)) { PendingExitOperatorDialog = "dialog" }];
        f.Tick(); f.Dispatcher.Answer();
        f.Source.Signal.KeyDown(true);
        f.Runs = [new("run", "A", false, new(), TimeSpan.FromSeconds(5)) { PendingExitOperatorDialog = "dialog" }];
        f.Tick(2);
        Assert.Equal(EmergencyTrigger.Escape, Assert.Single(f.Trips).Cause.Trigger);
    }

    [Fact]
    public void IdleUnansweredProbeAloneDoesNotTrigger()
    {
        using var f = new Fixture(); f.Tick(); f.Tick(100);
        Assert.Empty(f.Trips);
        f.Source.Signal.KeyDown(true); f.Source.Signal.KeyUp(true); f.Tick();
        Assert.Equal("ESC bei blockierter Oberfläche", Assert.Single(f.Trips).Cause.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenInputShortTapIsPreservedEvenIfAnsweredBeforePolling(bool answer)
    {
        using var f = new Fixture(); f.Tick();
        f.Clock.Advance(1.1); f.Source.Signal.KeyDown(true); f.Clock.Advance(.05); f.Source.Signal.KeyUp(true);
        f.Clock.Advance(.05); if (answer) f.Dispatcher.Answer();
        f.Tick();
        Assert.Equal("ESC bei blockierter Oberfläche", Assert.Single(f.Trips).Cause.Message);
        Assert.True(f.Trips[0].ProbeWait >= TimeSpan.FromSeconds(1.1));
    }

    [Fact]
    public void TapDuringRecoveredProbeTransitionStillUsesOriginalProbeAge()
    {
        using var f = new Fixture(); f.Tick(); f.Clock.Advance(1.2);
        f.Source.AfterDrain = () =>
        {
            f.Source.Signal.KeyDown(true); f.Clock.Advance(.01); f.Source.Signal.KeyUp(true);
            f.Clock.Advance(.01); f.Dispatcher.Answer();
        };
        f.Tick(); Assert.Empty(f.Trips);
        f.Tick();
        Assert.Equal("ESC bei blockierter Oberfläche", Assert.Single(f.Trips).Cause.Message);
        Assert.Equal(TimeSpan.FromSeconds(1.2), f.Trips[0].ProbeWait);
    }

    [Fact]
    public void NewPressAfterProbeRecoveryDoesNotInheritOldStall()
    {
        using var f = new Fixture(); f.Tick(); f.Clock.Advance(1.2); f.Dispatcher.Answer(); f.Tick();
        f.Clock.Advance(.01); f.Source.Signal.KeyDown(true); f.Clock.Advance(.01); f.Source.Signal.KeyUp(true);
        f.Dispatcher.Answer(); f.Tick(); Assert.Empty(f.Trips);
    }

    [Fact]
    public void HealthyShortTapNeverBecomesEmergencyBecauseUiBlocksLater()
    {
        using var f = new Fixture(); f.Tick();
        f.Clock.Advance(.1); f.Source.Signal.KeyDown(true); f.Clock.Advance(.1); f.Source.Signal.KeyUp(true);
        f.Tick(1.2);
        Assert.Empty(f.Trips);
    }

    [Fact]
    public void CompletedHoldSurvivesASecondTapBetweenWatchdogTicks()
    {
        using var f = new Fixture(); f.Tick(); f.Dispatcher.Answer();
        f.Source.Signal.KeyDown(true); f.Clock.Advance(2); f.Source.Signal.KeyUp(true);
        f.Source.Signal.KeyDown(true); f.Source.Signal.KeyUp(true); f.Tick();
        Assert.Equal("ESC 2 s gehalten", Assert.Single(f.Trips).Cause.Message);
    }

    [Fact]
    public void WatchdogDoesNotDeliverHealthyShortAbortThroughHook()
    {
        using var f = new Fixture(); f.Tick(); f.Dispatcher.Answer();
        f.Source.Signal.KeyDown(true); f.Clock.Advance(.1); f.Source.Signal.KeyUp(true); f.Tick();
        Assert.Empty(f.Trips); // only WPF may deliver the short abort, respecting child controls
    }

    [Fact]
    public void StaleCompletedGestureCannotReplayAfterNewerPress()
    {
        var clock = new Clock(); var state = new EscapeSafetyStateMachine(clock);
        Assert.Equal(EscapeAction.WorkerAbort, state.Evaluate(new(2, 0, 0, true, true), TimeSpan.Zero, TimeSpan.Zero).Action);
        Assert.Equal(EscapeAction.None, state.Evaluate(new(1, 0, 0, true, true), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)).Action);
    }
}
