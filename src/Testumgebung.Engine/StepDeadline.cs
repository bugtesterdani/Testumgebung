using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;

namespace Testumgebung.Engine;

/// <summary>Nonblocking watchdog view of a running limited step, including cancellation age if expired.</summary>
public sealed record StepLimitSnapshot(string NodeId, string Name, string Path, TimeSpan Limit, DateTimeOffset Started, TimeSpan Paused, TimeSpan? SinceCancellation);

/// <summary>One timer and linked cancellation source per limited step; cancellation never cancels the surrounding run phase.</summary>
internal sealed class StepDeadline : IAsyncDisposable, IClock
{
    private readonly TestRun _run;
    private readonly StepDefinition _step;
    private readonly string _path;
    private readonly TimeSpan _limit;
    private readonly CancellationToken _phase;
    private readonly StepDeadline? _caller;
    private readonly CancellationTokenSource _stepStop;
    private readonly CancellationTokenSource _timerStop = new();
    private readonly object _gate = new();
    private readonly DateTimeOffset _started;
    private readonly Func<DateTimeOffset> _readNow;
    private readonly long _startedTimestamp;
    private readonly bool _autoVirtual;
    private Task _monitor = Task.CompletedTask;
    private Task _cancellation = Task.CompletedTask;
    private int _pauseDepth;
    private TimeSpan _pauseStarted, _paused;
    private bool _finished;
    private sealed record Timing(TimeSpan Paused);
    private Timing _timing = new(TimeSpan.Zero);
    private sealed record Expiration(long Timestamp);
    private Expiration? _expiration;

    public StepDeadline(TestRun run, StepDefinition step, string path, double seconds, ExecutionPhase phase)
    {
        _run = run; _step = step; _path = path; _limit = TimeSpan.FromSeconds(seconds); _phase = phase.Token; _caller = phase.CallerDeadline;
        _stepStop = CancellationTokenSource.CreateLinkedTokenSource(_phase);
        _readNow = run.Clock is VirtualClock virtualClock ? virtualClock.CaptureTimeline() : () => run.Clock.Now;
        _started = _readNow();
        _startedTimestamp = run.Options.SafetyTimeProvider.GetTimestamp();
        _autoVirtual = run.Clock is VirtualClock { AutoAdvances: true };
    }

    public CancellationToken Token => _stepStop.Token;
    public bool Expired => Volatile.Read(ref _expiration) is not null;
    internal bool ChainExpired => Expired || _caller?.ChainExpired == true;
    public string Message => $"Zeitlimit von {_limit.TotalSeconds:G} s überschritten";
    public DateTimeOffset Now => _run.Clock.Now;
    public DateTimeOffset MonotonicNow => _run.Clock.MonotonicNow;
    private TimeSpan Elapsed => _run.Clock is SystemClock
        ? _run.Options.SafetyTimeProvider.GetElapsedTime(_startedTimestamp) : VirtualElapsed();
    private TimeSpan VirtualElapsed()
    {
        var now = _readNow();
        // A nested parallel branch can be ahead of its caller's virtual timeline until it joins.
        if (_run.Clock is IParallelClock { AdvancesBranches: true } && _run.Clock.Now > now) now = _run.Clock.Now;
        return now - _started;
    }

    private TimeSpan Remaining => _limit - (Elapsed - _paused - (_pauseDepth > 0 ? Elapsed - _pauseStarted : TimeSpan.Zero));

    public void Start() => _monitor = MonitorAsync();

    public StepLimitSnapshot Snapshot()
    {
        var expired = Volatile.Read(ref _expiration);
        return new(_step.Id, _step.Name, _path, _limit, _started, Volatile.Read(ref _timing).Paused, expired is null ? null : _run.Options.SafetyTimeProvider.GetElapsedTime(expired.Timestamp));
    }

    public void ChangePause(int delta)
    {
        lock (_gate)
        {
            if (_finished) return;
            var previous = _pauseDepth;
            if (previous == 0 && delta > 0) _pauseStarted = Elapsed;
            _pauseDepth = Math.Max(0, _pauseDepth + delta);
            if (_pauseDepth == 0 && previous > 0) _paused += Elapsed - _pauseStarted;
            PublishTiming();
        }
    }

    private void PublishTiming() => Volatile.Write(ref _timing, new(_paused + (_pauseDepth > 0 ? Elapsed - _pauseStarted : TimeSpan.Zero)));

    private bool ExpireIfDue()
    {
        RunSafetyIncident incident;
        lock (_gate)
        {
            if (_finished || _phase.IsCancellationRequested || _caller?.ChainExpired == true || Expired || _pauseDepth > 0 || Remaining > TimeSpan.Zero) return false;
            Volatile.Write(ref _expiration, new(_run.Options.SafetyTimeProvider.GetTimestamp()));
            incident = _run.CaptureSafetyIncident("schrittlimit", _step.Id, Message);
            _cancellation = _stepStop.CancelAsync();
        }
        _run.PublishSafetyIncident(incident);
        return true;
    }

    internal bool CheckLimit()
    {
        if (_caller?.CheckLimit() == true) return true;
        ExpireIfDue();
        return ChainExpired;
    }

    private async Task MonitorAsync()
    {
        try
        {
            while (!_timerStop.IsCancellationRequested && !_phase.IsCancellationRequested && !Expired)
            {
                if (ExpireIfDue()) return;
                TimeSpan wait;
                lock (_gate)
                {
                    PublishTiming();
                    var remaining = _pauseDepth > 0 ? TimeSpan.FromMilliseconds(250) : Remaining;
                    wait = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 1, 250));
                }
                // An auto-advancing virtual clock must not advance solely because a timer exists.
                if (_autoVirtual) await Task.Delay(10, _timerStop.Token).ConfigureAwait(false);
                else await _run.Clock.Delay(wait, _timerStop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_timerStop.IsCancellationRequested) { }
    }

    // Cooperative virtual delays must stop at the deadline rather than advance an entire long wait.
    public async Task Delay(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (!_autoVirtual)
        {
            await _run.Clock.Delay(duration, cancellationToken).ConfigureAwait(false);
            return;
        }
        TimeSpan delay;
        lock (_gate) delay = _pauseDepth == 0 && Remaining < duration ? MaxZero(Remaining) : duration;
        await (_caller ?? _run.Clock).Delay(delay, cancellationToken).ConfigureAwait(false);
        ExpireIfDue();
        Token.ThrowIfCancellationRequested();
    }

    private static TimeSpan MaxZero(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    public async ValueTask DisposeAsync()
    {
        ExpireIfDue(); // even a quick return following a virtual clock advance must report ERROR
        lock (_gate) _finished = true;
        await _timerStop.CancelAsync().ConfigureAwait(false);
        await _monitor.ConfigureAwait(false);
        try { await _cancellation.ConfigureAwait(false); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Schrittlimit-Abbruch: " + ex.Message); }
        finally { _stepStop.Dispose(); _timerStop.Dispose(); }
    }
}

public sealed partial class TestRun
{
    private readonly AsyncLocal<StepDeadline[]?> _callingStepDeadlines = new();
    internal StepDeadline[] CallingStepDeadlines => _callingStepDeadlines.Value ?? [];

    private IDisposable EnterCallingStep(StepDeadline? deadline)
    {
        var previous = _callingStepDeadlines.Value;
        if (deadline is not null) _callingStepDeadlines.Value = [.. CallingStepDeadlines, deadline];
        return new Callback(() => _callingStepDeadlines.Value = previous);
    }

    internal static IDisposable PauseCallingSteps(StepDeadline[] callers, StepDeadline? current)
    {
        var paused = current is null ? callers : [.. callers, current];
        foreach (var timer in paused) timer.ChangePause(1);
        return new Callback(() => { foreach (var timer in paused) timer.ChangePause(-1); });
    }

    private readonly object _stepDeadlineGate = new();
    private StepDeadline[] _stepDeadlines = [];
    private int _stepPauseDepth;

    public IReadOnlyList<StepLimitSnapshot> StepLimits => Volatile.Read(ref _stepDeadlines)
        .Select(timer => timer.Snapshot()).ToArray();

    private StepDeadline? BeginStepDeadline(StepDefinition step, string path, ExecutionPhase phase)
    {
        var seconds = Options.StepLimit.Resolve(step);
        if (seconds == 0) return null;
        var timer = new StepDeadline(this, step, path, seconds, phase);
        lock (_stepDeadlineGate)
        {
            if (_stepPauseDepth > 0) timer.ChangePause(_stepPauseDepth);
            Volatile.Write(ref _stepDeadlines, [.. _stepDeadlines, timer]);
        }
        timer.Start();
        return timer;
    }

    private async ValueTask EndStepDeadlineAsync(StepDeadline? timer)
    {
        if (timer is null) return;
        try { await timer.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            lock (_stepDeadlineGate)
                Volatile.Write(ref _stepDeadlines, _stepDeadlines.Where(current => !ReferenceEquals(current, timer)).ToArray());
        }
    }

    internal void ChangeStepDeadlinePause(int delta)
    {
        lock (_stepDeadlineGate)
        {
            _stepPauseDepth = Math.Max(0, _stepPauseDepth + delta);
            foreach (var timer in _stepDeadlines) timer.ChangePause(delta);
        }
    }
}
