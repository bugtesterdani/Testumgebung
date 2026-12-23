using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;

namespace Testumgebung.Engine;

/// <summary>Immutable progress, independent of engine locks and UI event delivery.</summary>
public sealed record RegularStepProgress(long Count, long Timestamp, TimeSpan? AfterAbort = null);

public sealed partial class TestRun
{
    private RegularStepProgress _regularProgress = new(0, 0);
    private IReadOnlyList<ExecutionFrame> _safetyStack = Array.Empty<ExecutionFrame>();
    private sealed record AbortReport(long Timestamp, TimeSpan Paused);
    private AbortReport? _operatorAbort;
    private ExitOperatorWait? _exitOperatorWait;

    // Only the native operator block in a serial exit can establish this wait. The actual
    // pending answer task (not a transient engine/UI state) proves that it is still waiting.
    internal ExitOperatorWait? BeginExitOperatorWait(StepDefinition step, ExecutionPhase phase, string displayId, CancellationToken token)
    {
        if (!phase.IsExit || step.BlockType != BlockCatalog.Operator || ExecutionBranch.Value is { Length: > 0 }) return null;
        var wait = new ExitOperatorWait(this, displayId, token);
        return Interlocked.CompareExchange(ref _exitOperatorWait, wait, null) is null ? wait : null;
    }

    internal sealed class ExitOperatorWait(TestRun run, string displayId, CancellationToken token) : IDisposable
    {
        private Task? _answer;
        internal void Presented(Task answer) => Volatile.Write(ref _answer, answer);
        internal string? PendingId => !token.IsCancellationRequested && Volatile.Read(ref _answer) is { IsCompleted: false } ? displayId : null;
        public void Dispose() => Interlocked.CompareExchange(ref run._exitOperatorWait, null, this);
    }

    /// <summary>Nonblocking watchdog snapshot. Emergency fences, cancellation, a completed answer
    /// or concurrent operations end/deny the exemption even if the engine continuation is stuck.</summary>
    public string? PendingExitOperatorDialog
    {
        get
        {
            var dialog = Volatile.Read(ref _exitOperatorWait)?.PendingId;
            if (dialog is null || IsEmergencyStopped || Volatile.Read(ref _targetedActive) != 0) return null;
            if (Options.AccessJournal?.Open.Any(access => access.RunId == RunId) == true) return null;
            return dialog;
        }
    }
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
