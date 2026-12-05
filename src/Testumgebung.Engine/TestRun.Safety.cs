namespace Testumgebung.Engine;

/// <summary>Immutable progress, independent of engine locks and UI event delivery.</summary>
public sealed record RegularStepProgress(long Count, long Timestamp);

public sealed partial class TestRun
{
    private RegularStepProgress _regularProgress = new(0, 0);
    private IReadOnlyList<ExecutionFrame> _safetyStack = Array.Empty<ExecutionFrame>();
    private long _operatorAbortTimestamp;
    private int _operatorAbortReported;
    public RegularStepProgress RegularProgress => Volatile.Read(ref _regularProgress);
    public long RegularStepStarts => RegularProgress.Count;
    public IReadOnlyList<ExecutionFrame> SafetyStack => Volatile.Read(ref _safetyStack);
    public bool HasOperatorAbort => Volatile.Read(ref _operatorAbortReported) == 1;
    public long OperatorAbortTimestamp => Interlocked.Read(ref _operatorAbortTimestamp);

    /// <summary>Report before abort-related UI work; repeated clicks retain the first deadline.</summary>
    public void ReportOperatorAbort()
    {
        if (Interlocked.CompareExchange(ref _operatorAbortReported, -1, 0) != 0) return;
        Interlocked.Exchange(ref _operatorAbortTimestamp, Options.SafetyTimeProvider.GetTimestamp());
        Volatile.Write(ref _operatorAbortReported, 1);
    }

    private void RecordRegularStepStart()
    {
        RegularStepProgress previous, next;
        do
        {
            previous = RegularProgress;
            next = new(previous.Count + 1, Options.SafetyTimeProvider.GetTimestamp());
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref _regularProgress, next, previous), previous));
    }

    private void PublishSafetyStack() => Volatile.Write(ref _safetyStack, Array.AsReadOnly(_stack.ToArray()));
}
