using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation;

public sealed record SafetyRunSnapshot(string RunId, string Station, bool Paused, EmergencyStopOptions Options,
    TimeSpan? AbortElapsed = null, TimeSpan? LastRegularStartAfterAbort = null)
{
    public IReadOnlyList<Testumgebung.Engine.StepLimitSnapshot> StepLimits { get; init; } = [];
    public string? PendingExitOperatorDialog { get; init; }
    public static SafetyRunSnapshot FromRun(Testumgebung.Engine.TestRun run)
    {
        var progress = run.RegularProgress;
        return new(run.RunId, run.Options.StationName, run.Options.Debugger?.IsSafetyPaused == true,
            run.Options.EmergencyStop, run.OperatorAbortElapsed, progress.AfterAbort)
            { StepLimits = run.StepLimits, PendingExitOperatorDialog = run.PendingExitOperatorDialog };
    }
}

public sealed record SafetyWatchdogTrip(EmergencyCause Cause, TimeSpan ProbeWait);

/// <summary>Additional safety rules run on the watchdog thread and must only read nonblocking snapshots.</summary>
public interface ISafetyWatchdogRule
{
    // Independent rules also run before reading engine snapshots; they must not depend on runs.
    bool MonitorWhenIdle => false;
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
    private readonly IEscapeKeySource? _escape;
    private readonly Func<bool>? _emergencyActive;
    private readonly Func<bool>? _monitorIdle;
    private sealed record Health(long Checked, ProbeAnswer Answer);
    private Health? _health;
    private readonly EscapeSafetyStateMachine _escapeState;
    private sealed record ProbeAnswer(long Probe, long Time);
    private ProbeAnswer _answer = new(0, 0);
    private sealed record ProbeInterval(long Started, long Answered);
    private ProbeInterval? _previousProbe;
    private readonly ManualResetEvent _stop = new(false);
    private Thread? _thread;
    private long _nextProbe, _pendingProbe, _probeStarted;
    private bool _fired;
    private int _disposed;
    private readonly Dictionary<string, AbortWaitBudget> _abortWaits = new(StringComparer.Ordinal);

    // Count only intervals bracketed by observations of the same pending dialog. The
    // uncertain interval before/after a dialog still counts, conservatively. Never reset
    // the first-abort deadline or the independent regular-step grace period.
    private sealed class AbortWaitBudget
    {
        private string? _previousDialog;
        private TimeSpan _previousElapsed, _excluded;
        public TimeSpan ActiveElapsed { get; private set; }
        public void Observe(TimeSpan elapsed, string? dialog)
        {
            if (elapsed < _previousElapsed) _excluded = TimeSpan.Zero;
            else if (dialog is not null && dialog == _previousDialog) _excluded += elapsed - _previousElapsed;
            _previousDialog = dialog;
            _previousElapsed = elapsed;
            ActiveElapsed = elapsed - _excluded;
        }
    }

    public SafetyWatchdog(IUiDispatcher dispatcher, Func<IReadOnlyList<SafetyRunSnapshot>> readRuns,
        Action<SafetyWatchdogTrip> trip, TimeProvider? timeProvider = null,
        IReadOnlyList<ISafetyWatchdogRule>? rules = null, Action<Exception>? log = null, IEscapeKeySource? escape = null,
        Func<bool>? emergencyActive = null, Func<bool>? monitorIdle = null)
    {
        _dispatcher = dispatcher;
        _readRuns = readRuns;
        _trip = trip;
        _clock = timeProvider ?? TimeProvider.System;
        _rules = rules ?? [];
        _escape = escape;
        _emergencyActive = emergencyActive;
        _monitorIdle = monitorIdle;
        _escapeState = new(_clock);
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
            catch (Exception ex)
            {
                try { _log(ex); }
                catch (Exception) { /* Monitoring must survive a failed logger. */ }
            }
        }
    }

    /// <summary>Single monitoring iteration; deterministic with an injected monotonic TimeProvider.</summary>
    public void Check()
    {
        CheckCore();
        Volatile.Write(ref _health, new(_clock.GetTimestamp(), Volatile.Read(ref _answer)));
    }

    public bool IsHealthy(TimeSpan uiTimeout)
    {
        var health = Volatile.Read(ref _health);
        return Volatile.Read(ref _disposed) == 0 && health is { Answer.Probe: > 0 }
            && _emergencyActive?.Invoke() != true
            && _clock.GetElapsedTime(health.Checked) < TimeSpan.FromSeconds(1.5)
            && _clock.GetElapsedTime(health.Answer.Time) < uiTimeout;
    }

    private void CheckCore()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var now = _clock.GetTimestamp();
        if (CheckEscape()) return;
        if (CheckIndependentRules()) return;
        var runs = _readRuns();
        ObserveAbortWaits(runs);
        var active = runs.Where(run => !run.Paused).ToArray();
        if (active.Length == 0)
        {
            if (_escape is null && _monitorIdle?.Invoke() != true) _pendingProbe = 0;
            else CheckInput([], now);
            if (runs.Count == 0) _fired = false;
            return;
        }
        if (_fired) return;
        if (CheckAbort(active)) return;
        foreach (var rule in _rules.Where(rule => !rule.MonitorWhenIdle))
            if (rule.Evaluate(active, _clock.GetUtcNow()) is { } cause) { Fire(cause, TimeSpan.Zero); return; }
        CheckInput(active, now);
    }

    private bool CheckIndependentRules()
    {
        var cause = _rules.Where(rule => rule.MonitorWhenIdle)
            .Select(rule => rule.Evaluate([], _clock.GetUtcNow())).FirstOrDefault(candidate => candidate is not null);
        if (cause is null) return false;
        // The emergency coordinator latches synchronously and releases only on acknowledgement.
        if (_emergencyActive is null ? !_fired : !_emergencyActive())
            Fire(cause, TimeSpan.Zero);
        return true;
    }

    private void ObserveAbortWaits(IReadOnlyList<SafetyRunSnapshot> runs)
    {
        var aborting = runs.Where(run => run.AbortElapsed is not null).ToArray();
        var ids = aborting.Select(run => run.RunId).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _abortWaits.Keys.Where(id => !ids.Contains(id)).ToArray()) _abortWaits.Remove(id);
        foreach (var run in aborting)
        {
            if (!_abortWaits.TryGetValue(run.RunId, out var budget)) _abortWaits.Add(run.RunId, budget = new());
            budget.Observe(run.AbortElapsed!.Value, run.Paused ? null : run.PendingExitOperatorDialog);
        }
    }

    private bool CheckAbort(IEnumerable<SafetyRunSnapshot> runs)
    {
        foreach (var run in runs)
        {
            if (!_abortWaits.TryGetValue(run.RunId, out var budget)) continue;
            var lateStep = run.LastRegularStartAfterAbort is { } start &&
                start > TimeSpan.FromSeconds(run.Options.KarenzNachAbbruch);
            if (!lateStep && budget.ActiveElapsed < TimeSpan.FromSeconds(run.Options.AbbruchHoechstdauer)) continue;
            var message = lateStep ? "Regulärer Schritt nach Werkerabbruch und Karenz gestartet." : "Werkerabbruch ohne Wirkung.";
            Fire(new(EmergencyTrigger.Watchdog, _clock.GetUtcNow(), run.Station, message), ProbeWait());
            return true;
        }
        return false;
    }

    private void CheckInput(IReadOnlyList<SafetyRunSnapshot> runs, long now)
    {
        if (_pendingProbe != 0 && Volatile.Read(ref _answer).Probe != _pendingProbe)
        {
            var wait = _clock.GetElapsedTime(_probeStarted, now);
            if (runs.Count > 0 && wait >= TimeSpan.FromSeconds(runs.Min(run => run.Options.OberflaecheOhneAntwort)))
                Fire(new(EmergencyTrigger.Watchdog, _clock.GetUtcNow(), null,
                    $"Oberfläche reagiert seit {wait.TotalSeconds:F1} s nicht."), wait);
            return;
        }
        if (_pendingProbe != 0 && _clock.GetElapsedTime(_probeStarted, now) < TimeSpan.FromMilliseconds(500)) return;
        var previousAnswer = Volatile.Read(ref _answer);
        if (_pendingProbe != 0 && previousAnswer.Probe == _pendingProbe)
            _previousProbe = new(_probeStarted, previousAnswer.Time);
        var probe = ++_nextProbe;
        _pendingProbe = probe;
        _probeStarted = _clock.GetTimestamp();
        _dispatcher.PostInput(() => Volatile.Write(ref _answer, new(probe, _clock.GetTimestamp())));
    }

    private TimeSpan ProbeWait() => _pendingProbe == 0 || Volatile.Read(ref _answer).Probe == _pendingProbe
        ? TimeSpan.Zero : _clock.GetElapsedTime(_probeStarted);
    private bool CheckEscape()
    {
        if (_escape is null) return false;
        var key = _escape.Read();
        foreach (var completed in _escape.ReadCompleted())
            if (EvaluateEscape(completed)) return true;
        return EvaluateEscape(key);
    }
    private bool EvaluateEscape(EscapeKeySnapshot key)
    {
        var atPress = ProbeWaitAt(key.Started);
        var decision = _escapeState.Evaluate(key, atPress, ProbeWait());
        if (decision.Action != EscapeAction.Emergency) return false;
        var currentWait = ProbeWait();
        Fire(new(EmergencyTrigger.Escape, _clock.GetUtcNow(), null, decision.Message!), currentWait > atPress ? currentWait : atPress);
        return true;
    }
    private TimeSpan ProbeWaitAt(long timestamp)
    {
        var answer = Volatile.Read(ref _answer);
        var wasOpen = _pendingProbe != 0 && timestamp >= _probeStarted &&
            (answer.Probe != _pendingProbe || answer.Time > timestamp);
        var wait = wasOpen ? _clock.GetElapsedTime(_probeStarted, timestamp) : TimeSpan.Zero;
        // A probe may recover and be replaced just after the keyboard snapshot was read.
        if (_previousProbe is not { } previous || timestamp < previous.Started || timestamp >= previous.Answered) return wait;
        var earlier = _clock.GetElapsedTime(previous.Started, timestamp);
        return earlier > wait ? earlier : wait;
    }
    private void Fire(EmergencyCause cause, TimeSpan wait)
    {
        _fired = true;
        try { _trip(new(cause, wait)); }
        catch (Exception) { _fired = false; throw; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Set();
        if (_thread is null || (_thread != Thread.CurrentThread && _thread.Join(TimeSpan.FromSeconds(1)))) _stop.Dispose();
    }
}
