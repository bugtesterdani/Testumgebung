using System.Collections.Concurrent;
using Testumgebung.Contracts;

namespace Testumgebung.Engine;

public sealed partial class TestRun
{
    private EmergencyCause? _emergencyCause;
    private readonly TaskCompletionSource<RunStatus> _emergencyCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<string, DutRunStarted> _emergencyDuts = new();
    private readonly ConcurrentDictionary<string, Func<string>> _emergencyDutIds = new();
    public bool IsEmergencyStopped => Volatile.Read(ref _emergencyCause) is not null;
    public EmergencyCause? EmergencyCause => Volatile.Read(ref _emergencyCause);

    internal void CheckEmergencyAccess()
    {
        if (EmergencyCause is { } cause) throw new EmergencyStopException("Notabschaltung: " + cause);
    }

    /// <summary>Fence first; completion never waits for a noncooperative step or its exit groups.</summary>
    public bool EmergencyStop(EmergencyCause cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        if (Interlocked.CompareExchange(ref _emergencyCause, cause, null) is not null) return false;
        var status = new RunStatus(ResultRating.Error, cause.OperatorInitiated || OperatorAborted);
        _emergencyCompletion.TrySetResult(status);
        _abort.EmergencyStop(cause.OperatorInitiated);
        Options.Debugger?.CodeStop();
        Options.Debugger?.Continue();
        foreach (var lease in _scopeReservations.Values) lease.Dispose();
        _scopeReservations.Clear();
        Resources.ReleaseRun(RunId);
        EmitEmergency(new Diagnostic(null, "Notabschaltung: " + cause) { Time = Clock.Now, RunId = RunId });
        foreach (var started in _emergencyDuts.Values)
        {
            var dutId = _emergencyDutIds.TryGetValue(started.DutRunId, out var read) ? read() : "";
            EmitEmergency(new DutRunCompleted(started.DutRunId, dutId, status, started.Time, Definition.Version)
            { Time = Clock.Now, RunId = RunId, NodeId = started.NodeId, Path = started.Path, Order = started.Order });
        }
        EmitEmergency(new StateChanged(EngineState.Completed) { Time = Clock.Now, RunId = RunId });
        return true;
    }

    private void EmitEmergency(EngineEvent e) => EmitCore(e, true);
    public void TerminateEmergencyProcesses() => Processes.Dispose();
}
