using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation;

public sealed record SafetyRunSnapshot(string RunId, string Station, bool Paused, EmergencyStopOptions Options,
    TimeSpan? AbortElapsed = null, TimeSpan? LastRegularStartAfterAbort = null);

public sealed record SafetyWatchdogTrip(EmergencyCause Cause, TimeSpan ProbeWait);

/// <summary>Additional safety rules run on the watchdog thread and must only read nonblocking snapshots.</summary>
public interface ISafetyWatchdogRule
{
    EmergencyCause? Evaluate(IReadOnlyList<SafetyRunSnapshot> runs, DateTimeOffset now);
}

/// <summary>One dedicated thread per application; input probes and engine progress do not depend on the pool.</summary>
public sealed class SafetyWatchdog : IDisposable
{
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<IReadOnlyList<SafetyRunSnapshot>> _readRuns;
    private readonly Action<SafetyWatchdogTrip> _trip;
    private readonly Action<Exception> _log;
    private readonly TimeProvider _clock;
    private readonly IReadOnlyList<ISafetyWatchdogRule> _rules;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Dictionary<string, PauseTime> _pauses = new();
    private Thread? _thread;
    private long _nextProbe, _pendingProbe, _answeredProbe, _probeStarted, _previousTick;
    private bool _fired, _hasPreviousTick;
    private int _disposed;
    private sealed record PauseTime(TimeSpan Duration, bool Paused);

    public SafetyWatchdog(IUiDispatcher dispatcher, Func<IReadOnlyList<SafetyRunSnapshot>> readRuns,
        Action<SafetyWatchdogTrip> trip, TimeProvider? timeProvider = null,
        IReadOnlyList<ISafetyWatchdogRule>? rules = null, Action<Exception>? log = null)
    {
        _dispatcher = dispatcher;
        _readRuns = readRuns;
        _trip = trip;
        _clock = timeProvider ?? TimeProvider.System;
        _rules = rules ?? [];
        _log = log ?? (error => System.Diagnostics.Trace.TraceError(error.ToString()));
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_thread is not null) throw new InvalidOperationException("Watchdog wurde bereits gestartet.");
        _thread = new Thread(Monitor) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Sicherheits-Watchdog" };
        _thread.Start();
    }

    private void Monitor()
    {
        while (!_stop.WaitOne(TimeSpan.FromMilliseconds(250)))
        {
            try { Check(); }
            catch (Exception ex) { _log(ex); }
        }
    }

    /// <summary>Single monitoring iteration; deterministic with an injected monotonic TimeProvider.</summary>
    public void Check()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var now = _clock.GetTimestamp();
        var delta = _hasPreviousTick ? _clock.GetElapsedTime(_previousTick, now) : TimeSpan.Zero;
        _previousTick = now;
        _hasPreviousTick = true;
        var runs = _readRuns();
        foreach (var id in _pauses.Keys.Except(runs.Select(run => run.RunId)).ToArray()) _pauses.Remove(id);
        foreach (var run in runs)
        {
            _pauses.TryGetValue(run.RunId, out var previous);
            var duration = previous?.Duration ?? TimeSpan.Zero;
            if (run.AbortElapsed is not null && (run.Paused || previous?.Paused == true)) duration += delta;
            _pauses[run.RunId] = new(duration, run.Paused);
        }
        var active = runs.Where(run => !run.Paused).ToArray();
        if (active.Length == 0)
        {
            _pendingProbe = 0;
            if (runs.Count == 0) _fired = false;
            return;
        }
        if (_fired) return;
        if (CheckAbort(active)) return;
        foreach (var rule in _rules)
            if (rule.Evaluate(active, _clock.GetUtcNow()) is { } cause) { Fire(cause, TimeSpan.Zero); return; }
        CheckInput(active, now);
    }

    private bool CheckAbort(IEnumerable<SafetyRunSnapshot> runs)
    {
        foreach (var run in runs)
        {
            if (run.AbortElapsed is not { } elapsed) continue;
            var paused = _pauses[run.RunId].Duration;
            var lateStep = run.LastRegularStartAfterAbort is { } start &&
                start - paused > TimeSpan.FromSeconds(run.Options.KarenzNachAbbruch);
            if (!lateStep && elapsed - paused < TimeSpan.FromSeconds(run.Options.AbbruchHoechstdauer)) continue;
            var message = lateStep ? "Regulärer Schritt nach Werkerabbruch und Karenz gestartet." : "Werkerabbruch ohne Wirkung.";
            Fire(new(EmergencyTrigger.Watchdog, _clock.GetUtcNow(), run.Station, message), ProbeWait());
            return true;
        }
        return false;
    }

    private void CheckInput(IReadOnlyList<SafetyRunSnapshot> runs, long now)
    {
        if (_pendingProbe != 0 && Volatile.Read(ref _answeredProbe) != _pendingProbe)
        {
            var wait = _clock.GetElapsedTime(_probeStarted, now);
            if (wait >= TimeSpan.FromSeconds(runs.Min(run => run.Options.OberflaecheOhneAntwort)))
                Fire(new(EmergencyTrigger.Watchdog, _clock.GetUtcNow(), null,
                    $"Oberfläche reagiert seit {wait.TotalSeconds:F1} s nicht."), wait);
            return;
        }
        if (_pendingProbe != 0 && _clock.GetElapsedTime(_probeStarted, now) < TimeSpan.FromMilliseconds(500)) return;
        var probe = ++_nextProbe;
        _pendingProbe = probe;
        _probeStarted = now;
        _dispatcher.PostInput(() => Volatile.Write(ref _answeredProbe, probe));
    }

    private TimeSpan ProbeWait() => _pendingProbe == 0 || Volatile.Read(ref _answeredProbe) == _pendingProbe
        ? TimeSpan.Zero : _clock.GetElapsedTime(_probeStarted);
    private void Fire(EmergencyCause cause, TimeSpan wait)
    {
        _fired = true;
        _trip(new(cause, wait));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        if (_thread is null || (_thread != Thread.CurrentThread && _thread.Join(TimeSpan.FromSeconds(1)))) _stop.Dispose();
    }
}
