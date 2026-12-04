using System.Collections.Concurrent;
using Testumgebung.Contracts;

namespace Testumgebung.Engine;

public sealed partial class TestRun
{
    private EmergencyCause? _emergencyCause;
    private int _emergencyFinalized;
    private int _targetedActive;
    internal bool IsFinished => IsEmergencyStopped || Volatile.Read(ref _completed);
    public bool IsExecuting => !IsFinished && (Volatile.Read(ref _started) != 0 || Volatile.Read(ref _targetedActive) > 0);
    internal long EmergencyEpoch { get; set; }
    private readonly TaskCompletionSource<RunStatus> _emergencyCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<string, DutRunStarted> _emergencyDuts = new();
    private readonly ConcurrentDictionary<string, Func<string>> _emergencyDutIds = new();
    public bool IsEmergencyStopped => Volatile.Read(ref _emergencyCause) is not null;
    public EmergencyCause? EmergencyCause => Volatile.Read(ref _emergencyCause);

    internal void CheckEmergencyAccess()
    {
        if (EmergencyCause is { } cause) throw new EmergencyStopException("Notabschaltung: " + cause);
        if (Options.EmergencyRegistry is { } registry && registry.Epoch != EmergencyEpoch)
            throw new EmergencyStopException("Notabschaltung: Zugriff eines früheren Laufs verworfen.");
    }

    /// <summary>Fence first; completion never waits for a noncooperative step or its exit groups.</summary>
    public bool EmergencyStop(EmergencyCause cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        var first = FenceEmergency(cause);
        if (Interlocked.Exchange(ref _emergencyFinalized, 1) != 0) return first;
        cause = EmergencyCause!;
        var status = new RunStatus(ResultRating.Error, cause.OperatorInitiated);
        _abort.EmergencyStop(cause.OperatorInitiated);
        Options.Debugger?.EmergencyStop();
        foreach (var lease in _scopeReservations.Values) lease.Dispose();
        _scopeReservations.Clear();
        Resources.ReleaseRun(RunId);
        EmitEmergency(new Diagnostic(null, "Notabschaltung: " + cause) { Time = Clock.Now, RunId = RunId });
        foreach (var started in _emergencyDuts.Values)
        {
            Interlocked.Increment(ref _dutsCompleted);
            var dutId = _emergencyDutIds.TryGetValue(started.DutRunId, out var read) ? read() : "";
            EmitEmergency(new DutRunCompleted(started.DutRunId, dutId, status, started.Time, Definition.Version)
            { Time = Clock.Now, RunId = RunId, NodeId = started.NodeId, Path = started.Path, Order = started.Order });
        }
        EmitEmergency(new StateChanged(EngineState.Completed) { Time = Clock.Now, RunId = RunId });
        return first;
    }

    internal bool FenceEmergency(EmergencyCause cause)
    {
        if (Interlocked.CompareExchange(ref _emergencyCause, cause, null) is not null) return false;
        Processes.EnterEmergency();
        _emergencyCompletion.TrySetResult(new RunStatus(ResultRating.Error, cause.OperatorInitiated));
        return true;
    }

    private void EmitEmergency(EngineEvent e) => EmitCore(e, true);
    public void TerminateEmergencyProcesses() => Processes.TerminateAll(TimeSpan.Zero);

    private async Task<TargetedExecutionResult> EmergencyTargetedAsync(Func<Task<TargetedExecutionResult>> execute)
    {
        Interlocked.Increment(ref _targetedActive);
        try
        {
            var execution = StartIsolatedExecution(execute);
            _ = execution.ContinueWith(ObserveDetachedCompletion, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            await Task.WhenAny(execution, _emergencyCompletion.Task).ConfigureAwait(false);
            return IsEmergencyStopped ? new(false, ResultRating.Error, "Notabschaltung") : await execution.ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref _targetedActive); }
    }

    private void ObserveDetachedCompletion(Task task)
    {
        var error = task.Exception; // Observe a zombie's fault even though its former caller has detached.
        if (IsEmergencyStopped) System.Diagnostics.Trace.TraceWarning($"Abgehängter Lauf {RunId} nachträglich beendet; Ergebnis verworfen. {error}");
    }

    private static Task<T> StartIsolatedExecution<T>(Func<Task<T>> execute)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            try
            {
                var execution = execute();
                _ = execution.ContinueWith(finished =>
                {
                    if (finished.IsCanceled) completion.TrySetCanceled();
                    else if (finished.Exception is { } error) completion.TrySetException(error.InnerExceptions);
                    else completion.TrySetResult(finished.Result);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true, Name = "Isolierte Prüfausführung" }.Start();
        return completion.Task;
    }
}
