namespace Testumgebung.Engine;

/// <summary>Immutable progress, independent of engine locks and UI event delivery.</summary>
public sealed record RegularStepProgress(long Count, long Timestamp, TimeSpan? AfterAbort = null);

public sealed partial class TestRun
{
    private RegularStepProgress _regularProgress = new(0, 0);
    private IReadOnlyList<ExecutionFrame> _safetyStack = Array.Empty<ExecutionFrame>();
    private sealed record AbortReport(long Timestamp, TimeSpan Paused);
    private AbortReport? _operatorAbort;
    public RegularStepProgress RegularProgress => Volatile.Read(ref _regularProgress);
    public long RegularStepStarts => RegularProgress.Count;
    public IReadOnlyList<ExecutionFrame> SafetyStack => Volatile.Read(ref _safetyStack);
    public bool HasOperatorAbort => Volatile.Read(ref _operatorAbort) is not null;
    public long OperatorAbortTimestamp => Volatile.Read(ref _operatorAbort)?.Timestamp ?? 0;
    private TimeSpan PausedDuration => Options.Debugger?.SafetyPauseDuration ?? TimeSpan.Zero;
    public TimeSpan? OperatorAbortElapsed
    {
        get
        {
            var abort = Volatile.Read(ref _operatorAbort);
            return abort is null ? null : Options.SafetyTimeProvider.GetElapsedTime(abort.Timestamp) - (PausedDuration - abort.Paused);
        }
    }

    /// <summary>Report before abort-related UI work; repeated clicks retain the first deadline.</summary>
    public void ReportOperatorAbort()
    {
        if (Volatile.Read(ref _operatorAbort) is not null) return;
        var report = new AbortReport(Options.SafetyTimeProvider.GetTimestamp(), PausedDuration);
        Interlocked.CompareExchange(ref _operatorAbort, report, null);
    }

    private void RecordRegularStepStart()
    {
        RegularStepProgress previous, next;
        do
        {
            previous = RegularProgress;
            var elapsed = OperatorAbortElapsed;
            next = new(previous.Count + 1, Math.Max(previous.Timestamp, Options.SafetyTimeProvider.GetTimestamp()),
                previous.AfterAbort is { } old && (elapsed is null || old > elapsed) ? old : elapsed);
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref _regularProgress, next, previous), previous));
    }

    private void PublishSafetyStack() => Volatile.Write(ref _safetyStack, Array.AsReadOnly(_stack.ToArray()));
}
