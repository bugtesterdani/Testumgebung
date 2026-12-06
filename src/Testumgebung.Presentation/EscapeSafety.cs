namespace Testumgebung.Presentation;

public sealed record EscapeKeySnapshot(long Press, long Started, long? Released, bool Eligible, bool Foreground);
public interface IEscapeKeySource
{
    EscapeKeySnapshot Read();
    IReadOnlyList<EscapeKeySnapshot> ReadCompleted() => [];
}

/// <summary>Single keyboard writer, atomic snapshots; repeats never restart the hold deadline.</summary>
public sealed class EscapeKeySignal(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private EscapeKeySnapshot _state = new(0, 0, 0, false, false);
    private readonly System.Collections.Concurrent.ConcurrentQueue<EscapeKeySnapshot> _completed = new();
    public EscapeKeySnapshot Read(bool foreground) => Volatile.Read(ref _state) with { Foreground = foreground };
    public IReadOnlyList<EscapeKeySnapshot> ReadCompleted(bool foreground)
    {
        var result = new List<EscapeKeySnapshot>();
        while (result.Count < 64 && _completed.TryDequeue(out var key)) result.Add(key with { Foreground = foreground });
        return result;
    }
    public void KeyDown(bool foreground)
    {
        var state = Volatile.Read(ref _state);
        if (state.Press != 0 && state.Released is null)
        {
            if (!foreground && state.Eligible) Volatile.Write(ref _state, state with { Eligible = false });
            return;
        }
        Volatile.Write(ref _state, new(state.Press + 1, _clock.GetTimestamp(), null, foreground, foreground));
    }
    public void KeyUp(bool foreground)
    {
        var state = Volatile.Read(ref _state);
        if (state.Released is not null) return;
        var completed = state with { Released = _clock.GetTimestamp(), Eligible = state.Eligible && foreground };
        Volatile.Write(ref _state, completed);
        _completed.Enqueue(completed);
    }
}

public enum EscapeAction { None, WorkerAbort, Emergency }
public sealed record EscapeDecision(EscapeAction Action, string? Message = null);

/// <summary>No hook or UI dependency. Short gestures are delivered by WPF; only emergency decisions use the watchdog.</summary>
public sealed class EscapeSafetyStateMachine(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private long _press;
    private bool _consumed;
    public EscapeDecision Evaluate(EscapeKeySnapshot key, TimeSpan probeWaitAtPress, TimeSpan currentProbeWait)
    {
        if (key.Press < _press) return new(EscapeAction.None);
        if (key.Press != _press) { _press = key.Press; _consumed = false; }
        if (key.Press == 0 || _consumed) return new(EscapeAction.None);
        if (!key.Eligible || !key.Foreground) { _consumed = true; return new(EscapeAction.None); }
        var held = _clock.GetElapsedTime(key.Started, key.Released ?? _clock.GetTimestamp());
        string? reason = held >= TimeSpan.FromSeconds(2) ? "ESC 2 s gehalten" : null;
        if (reason is null && (probeWaitAtPress > TimeSpan.FromSeconds(1) ||
            (key.Released is null && currentProbeWait > TimeSpan.FromSeconds(1)))) reason = "ESC bei blockierter Oberfläche";
        if (reason is not null) { _consumed = true; return new(EscapeAction.Emergency, reason); }
        if (key.Released is not null) { _consumed = true; return new(EscapeAction.WorkerAbort); }
        return new(EscapeAction.None);
    }
}
