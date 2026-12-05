using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Domain.Processes;

namespace Testumgebung.Workers;

/// <summary>Retains process ownership after a run/owner ends, including independent processes.</summary>
public sealed class ProcessCatalog
{
    public static ProcessCatalog Shared { get; } = new();
    private readonly ConcurrentDictionary<string, ExternalProcessRecord> _records = new();
    private readonly ConcurrentDictionary<string, byte> _released = new();
    private readonly object _registrationGate = new();
    private Timer? _sweeper;
    private int _blocked, _terminations;
    private long _epoch;
    public bool EmergencyBlocked => Volatile.Read(ref _blocked) != 0;
    internal long CaptureEpoch()
    {
        if (EmergencyBlocked) throw new EmergencyStopException("Notabschaltung: Prozessstarts bis zur Quittierung gesperrt.");
        return Volatile.Read(ref _epoch);
    }
    internal void CheckEpoch(long epoch)
    {
        if (EmergencyBlocked || epoch != Volatile.Read(ref _epoch)) throw new EmergencyStopException("Notabschaltung während des Prozessstarts.");
    }
    public void Fence() { lock (_registrationGate) { Volatile.Write(ref _blocked, 1); Interlocked.Increment(ref _epoch); } }
    public void Acknowledge() { lock (_registrationGate) Volatile.Write(ref _blocked, 0); }

    internal void Register(ExternalProcessRecord record, long epoch, Func<bool> sessionAllowsRegistration)
    {
        lock (_registrationGate)
        {
            CheckEpoch(epoch);
            if (!sessionAllowsRegistration()) throw new EmergencyStopException("Notabschaltung während der Prozessregistrierung.");
            _records[record.Handle] = record;
        }
    }

    internal void Release(ExternalProcessRecord record)
    {
        // Failed starts can be rejected before registration; retain them for cleanup after Stop.
        _records.TryAdd(record.Handle, record);
        _released[record.Handle] = 0;
        _ = record.Completion.ContinueWith(task =>
        {
            _ = task.Exception;
            Sweep();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var timer = new Timer(_ => Sweep(), null, 100, 1000);
        if (Interlocked.CompareExchange(ref _sweeper, timer, null) is not null) timer.Dispose();
    }

    private void Sweep()
    {
        if (Volatile.Read(ref _terminations) != 0) return;
        foreach (var handle in _released.Keys)
        {
            try
            {
                if (!_records.TryGetValue(handle, out var record)) { _released.TryRemove(handle, out _); continue; }
                if (!record.Completion.IsCompleted || record.EmergencyStopping || record.HasLivingProcesses) continue;
                if (_records.TryRemove(handle, out _)) { _released.TryRemove(handle, out _); record.Dispose(); }
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Prozesskatalog bereinigen: " + ex.Message); }
        }
        if (_released.IsEmpty) Interlocked.Exchange(ref _sweeper, null)?.Dispose();
    }

    public IReadOnlyList<ProcessTerminationResult> TerminateAll(TimeSpan grace) => Terminate(grace, null);
    internal IReadOnlyList<ProcessTerminationResult> Terminate(TimeSpan grace, string? session)
    {
        if (grace < TimeSpan.Zero || grace > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(grace));
        Interlocked.Increment(ref _terminations);
        try
        {
            IProcessTerminationTarget[] targets;
            lock (_registrationGate)
                targets = _records.Values.Where(record => session is null || record.SessionId == session).Cast<IProcessTerminationTarget>().ToArray();
            return new ProcessTerminationBatch(targets, grace, false).Run();
        }
        finally { Interlocked.Decrement(ref _terminations); Sweep(); }
    }
}
