namespace Testumgebung.Engine;

public sealed partial class DebugController
{
    private sealed record SafetyPause(int Depth, long Started, TimeSpan Completed);
    private SafetyPause _safetyPause = new(0, 0, TimeSpan.Zero);
    private TimeProvider SafetyClock => Run?.Options.SafetyTimeProvider ?? TimeProvider.System;
    public TimeSpan SafetyPauseDuration
    {
        get
        {
            var pause = Volatile.Read(ref _safetyPause);
            return pause.Completed + (pause.Depth > 0 ? SafetyClock.GetElapsedTime(pause.Started) : TimeSpan.Zero);
        }
    }
    private void ChangeSafetyPause(int delta)
    {
        SafetyPause previous, next;
        do
        {
            previous = Volatile.Read(ref _safetyPause);
            var depth = Math.Max(0, previous.Depth + delta);
            var elapsed = previous.Depth > 0 && depth == 0 ? SafetyClock.GetElapsedTime(previous.Started) : TimeSpan.Zero;
            next = new(depth, previous.Depth == 0 && depth > 0 ? SafetyClock.GetTimestamp() : previous.Started, previous.Completed + elapsed);
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref _safetyPause, next, previous), previous));
        Run?.ChangeStepDeadlinePause(delta);
    }
}
