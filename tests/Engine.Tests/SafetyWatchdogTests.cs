using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Engine.Tests;

public sealed class SafetyWatchdogTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }
    private sealed class Dispatcher : IUiDispatcher
    {
        public ConcurrentQueue<Action> Probes { get; } = new();
        public void Post(Action action) => throw new InvalidOperationException("Probe must use Input");
        public void PostInput(Action action) => Probes.Enqueue(action);
        public void Answer() { while (Probes.TryDequeue(out var answer)) answer(); }
    }
    private static SafetyRunSnapshot Running(string id = "A", bool paused = false, double? abort = null, double? step = null) =>
        new(id, id, paused, new(), abort is { } a ? TimeSpan.FromSeconds(a) : null, step is { } s ? TimeSpan.FromSeconds(s) : null);
    private sealed class Fixture : IDisposable
    {
        public Clock Clock { get; } = new();
        public Dispatcher Dispatcher { get; } = new();
        public List<SafetyWatchdogTrip> Trips { get; } = [];
        public IReadOnlyList<SafetyRunSnapshot> Runs = [Running()];
        public SafetyWatchdog Watchdog { get; }
        public Fixture() => Watchdog = new(Dispatcher, () => Runs, Trips.Add, Clock);
        public void Tick(double seconds = 0) { Clock.Advance(seconds); Watchdog.Check(); }
        public void Dispose() => Watchdog.Dispose();
    }

    [Fact]
    public void UnansweredInputTripsExactlyOnceAtDeadline()
    {
        using var f = new Fixture();
        f.Tick(); f.Tick(4.99);
        Assert.Empty(f.Trips);
        f.Tick(.01); f.Tick(10);
        var trip = Assert.Single(f.Trips);
        Assert.Equal(EmergencyTrigger.Watchdog, trip.Cause.Trigger);
        Assert.Contains("Oberfläche", trip.Cause.Message);
        Assert.Equal(TimeSpan.FromSeconds(5), trip.ProbeWait);
        Assert.Single(f.Dispatcher.Probes);
    }

    [Fact]
    public void ResponsiveInputAndOperatorDialogDoNotTrip()
    {
        using var f = new Fixture();
        for (var i = 0; i < 200; i++) { f.Tick(.25); f.Dispatcher.Answer(); }
        Assert.Empty(f.Trips);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IdleAndDebugPauseNeverTripAndResumeWithFreshProbe(bool pause)
    {
        using var f = new Fixture();
        f.Tick();
        f.Runs = pause ? [Running(paused: true)] : [];
        f.Tick(100);
        Assert.Empty(f.Trips);
        f.Dispatcher.Answer(); // stale acknowledgement must not answer the new probe
        f.Runs = [Running()];
        f.Tick(); f.Tick(4.9);
        Assert.Empty(f.Trips);
        f.Tick(.1);
        Assert.Single(f.Trips);
    }

    [Fact]
    public void AnotherActiveStationStillProtectsUiWhileOneIsPaused()
    {
        using var f = new Fixture();
        f.Runs = [Running(paused: true), Running("B")];
        f.Tick(); f.Tick(5);
        Assert.Single(f.Trips);
    }

    [Theory]
    [InlineData(2.9, false)]
    [InlineData(3.0, false)]
    [InlineData(3.1, true)]
    public void OnlyRegularStartsAfterGraceTrip(double start, bool expected)
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 4, step: start)];
        f.Tick();
        Assert.Equal(expected, f.Trips.Count == 1);
        if (expected) Assert.Contains("Regulärer Schritt", f.Trips[0].Cause.Message);
    }

    [Theory]
    [InlineData(29.9, false)]
    [InlineData(30, true)]
    public void AbortDeadlineWorksWithoutFurtherSteps(double elapsed, bool expected)
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: elapsed)];
        f.Tick();
        Assert.Equal(expected, f.Trips.Count == 1);
        if (expected) Assert.Equal("Werkerabbruch ohne Wirkung.", f.Trips[0].Cause.Message);
    }

    [Fact]
    public void DebugPauseDoesNotConsumeAbortDeadline()
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 1)]; f.Tick();
        f.Runs = [Running(paused: true, abort: 2)]; f.Tick(1);
        f.Runs = [Running(paused: true, abort: 2)]; f.Tick(100);
        f.Runs = [Running(abort: 3)]; f.Tick(1);
        Assert.Empty(f.Trips);
    }

    [Fact]
    public void A_confirmed_exit_dialog_does_not_suspend_UI_input_watchdog()
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 1) with { PendingExitOperatorDialog = "dialog" }];
        f.Tick();
        f.Runs = [Running(abort: 6) with { PendingExitOperatorDialog = "dialog" }];
        f.Tick(5);
        Assert.Contains("Oberfläche", Assert.Single(f.Trips).Cause.Message);
    }

    [Fact]
    public void Late_regular_step_still_trips_during_intentional_exit_dialog()
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 1) with { PendingExitOperatorDialog = "dialog" }];
        f.Tick(); f.Dispatcher.Answer();
        f.Runs = [Running(abort: 50, step: 4) with { PendingExitOperatorDialog = "dialog" }];
        f.Tick(49);
        Assert.Contains("Regulärer Schritt", Assert.Single(f.Trips).Cause.Message);
    }

    [Fact]
    public void A_waiting_station_cannot_hide_a_different_stuck_station()
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 1) with { PendingExitOperatorDialog = "dialog" }, Running("B", abort: 1)];
        f.Tick(); f.Dispatcher.Answer();
        f.Runs = [Running(abort: 30) with { PendingExitOperatorDialog = "dialog" }, Running("B", abort: 30)];
        f.Tick(29);
        Assert.Equal("B", Assert.Single(f.Trips).Cause.Station);
    }

    [Fact]
    public void Consecutive_dialogs_never_reset_consumed_abort_budget()
    {
        using var f = new Fixture();
        f.Runs = [Running(abort: 10) with { PendingExitOperatorDialog = "one" }];
        f.Tick(); f.Dispatcher.Answer();
        f.Runs = [Running(abort: 100) with { PendingExitOperatorDialog = "one" }];
        f.Tick(90); f.Dispatcher.Answer();
        f.Runs = [Running(abort: 110) with { PendingExitOperatorDialog = "two" }];
        f.Tick(10); f.Dispatcher.Answer();
        f.Runs = [Running(abort: 200) with { PendingExitOperatorDialog = "two" }];
        f.Tick(90); f.Dispatcher.Answer();
        Assert.Empty(f.Trips);
        f.Runs = [Running(abort: 210)];
        f.Tick(10);
        Assert.Contains("Werkerabbruch ohne Wirkung", Assert.Single(f.Trips).Cause.Message);
    }

    [Fact]
    public void FreshRunCanTripAfterPreviousEmergencyEnded()
    {
        using var f = new Fixture(); f.Tick(); f.Tick(5);
        f.Runs = []; f.Tick();
        f.Runs = [Running("B")]; f.Tick(); f.Tick(5);
        Assert.Equal(2, f.Trips.Count);
    }

    private sealed class Rule : ISafetyWatchdogRule
    {
        public EmergencyCause? Evaluate(IReadOnlyList<SafetyRunSnapshot> runs, DateTimeOffset now) =>
            new(EmergencyTrigger.Watchdog, now, runs[0].Station, "Ausgangszeitlimit");
    }
    [Fact]
    public void AdditionalRuleCanTriggerWithoutUiDelivery()
    {
        var trips = new List<SafetyWatchdogTrip>();
        using var watchdog = new SafetyWatchdog(new Dispatcher(), () => [Running()], trips.Add, rules: [new Rule()]);
        watchdog.Check(); watchdog.Check();
        Assert.Equal("Ausgangszeitlimit", Assert.Single(trips).Cause.Message);
    }

    [Fact]
    public void MonitoringRetriesFailedShutdownAndSurvivesFailedLogging()
    {
        using var fired = new ManualResetEventSlim();
        var attempts = 0;
        using var watchdog = new SafetyWatchdog(new Dispatcher(), () => [Running(abort: 30)], _ =>
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Transient shutdown failure");
            fired.Set();
        }, log: _ => throw new IOException("Logging failed"));
        watchdog.Start();
        Assert.True(fired.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(2, Volatile.Read(ref attempts));
    }

    [Fact]
    public void DedicatedThreadRunsAndDisposeStopsIt()
    {
        var clock = new Clock();
        using var fired = new ManualResetEventSlim();
        Thread? actual = null;
        using var watchdog = new SafetyWatchdog(new Dispatcher(), () => [Running()], _ => { actual = Thread.CurrentThread; fired.Set(); }, clock);
        watchdog.Start();
        Assert.Throws<InvalidOperationException>(watchdog.Start);
        Thread.Sleep(350);
        clock.Advance(6);
        Assert.True(fired.Wait(TimeSpan.FromSeconds(3)));
        Assert.NotNull(actual);
        Assert.False(actual.IsThreadPoolThread);
        Assert.True(actual.IsBackground);
        Assert.Equal(ThreadPriority.AboveNormal, actual.Priority);
        watchdog.Dispose(); watchdog.Dispose();
        Assert.False(actual.IsAlive);
        Assert.Throws<ObjectDisposedException>(watchdog.Start);
    }

    [Fact]
    public void Hardware_health_requires_fresh_input_and_watchdog_progress_even_when_idle()
    {
        var clock = new Clock();
        var dispatcher = new Dispatcher();
        var emergency = false;
        using var watchdog = new SafetyWatchdog(dispatcher, () => [], _ => { }, clock,
            emergencyActive: () => emergency, monitorIdle: () => true);
        var timeout = TimeSpan.FromSeconds(5);
        watchdog.Check();
        Assert.False(watchdog.IsHealthy(timeout));
        dispatcher.Answer(); watchdog.Check();
        Assert.True(watchdog.IsHealthy(timeout));
        clock.Advance(2);
        Assert.False(watchdog.IsHealthy(timeout));
        watchdog.Check(); dispatcher.Answer(); watchdog.Check();
        Assert.True(watchdog.IsHealthy(timeout));
        clock.Advance(5); watchdog.Check();
        Assert.False(watchdog.IsHealthy(timeout));
        dispatcher.Answer(); watchdog.Check();
        Assert.True(watchdog.IsHealthy(timeout));
        emergency = true;
        Assert.False(watchdog.IsHealthy(timeout));
    }
}
