using Testumgebung.Contracts;
using Testumgebung.Domain.Processes;

namespace Testumgebung.Workers;

public sealed partial class CodeRuntime
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<WorkerProcess, byte> _emergencyWorkers = new();
    private IReadOnlyList<CodeRuntime> Runtimes()
    {
        var result = new HashSet<CodeRuntime>();
        var pending = new Stack<CodeRuntime>(); pending.Push(this);
        while (pending.TryPop(out var runtime))
        {
            if (!result.Add(runtime)) continue;
            foreach (var child in runtime._pythonEnvironments.Values) pending.Push(child);
        }
        return result.ToArray();
    }

    /// <summary>Fence pools before run cancellation can dispose a worker prematurely.</summary>
    public void PrepareEmergencyStop()
    {
        FenceForEmergency(); // Fence environment creation before taking the child-runtime snapshot.
        foreach (var runtime in Runtimes())
        {
            runtime.FenceForEmergency();
            foreach (var worker in runtime._all.Keys) { runtime._emergencyWorkers[worker] = 0; worker.PrepareEmergencyStop(); }
            runtime._idle.Clear();
        }
    }

    private void FenceForEmergency()
    {
        if (Interlocked.Exchange(ref _emergencyBlocked, 1) == 0) Interlocked.Increment(ref _emergencyEpoch);
    }

    public void AcknowledgeEmergencyStop()
    {
        foreach (var runtime in Runtimes()) Volatile.Write(ref runtime._emergencyBlocked, 0);
    }

    /// <summary>Legacy immediate stop leaves the pool available for subsequent direct callers.</summary>
    public void EmergencyStop()
    {
        var runtimes = Runtimes();
        foreach (var runtime in runtimes) { Interlocked.Increment(ref runtime._emergencyEpoch); runtime._idle.Clear(); }
        var targets = runtimes.SelectMany(runtime => runtime._all.Keys).Distinct().Cast<IProcessTerminationTarget>().ToArray();
        var results = new ProcessTerminationBatch(targets, TimeSpan.Zero, true).Run();
        var errors = results.Where(result => result.Status == ProcessTerminationStatus.Error).Select(result => new IOException(result.Error)).ToArray();
        if (errors.Length != 0) throw new AggregateException("Code-Worker nicht vollständig beendet.", errors);
    }

    public IReadOnlyList<ProcessTerminationResult> EmergencyStop(TimeSpan grace)
    {
        if (grace < TimeSpan.Zero || grace > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(grace));
        PrepareEmergencyStop();
        var runtimes = Runtimes();
        var targets = runtimes.SelectMany(runtime => runtime._all.Keys.Concat(runtime._emergencyWorkers.Keys)).Distinct().Cast<IProcessTerminationTarget>().ToArray();
        try { return new ProcessTerminationBatch(targets, grace, true).Run(); }
        finally
        {
            foreach (var runtime in runtimes)
                foreach (var worker in runtime._emergencyWorkers.Keys.Where(worker => !worker.IsAlive)) runtime._emergencyWorkers.TryRemove(worker, out _);
        }
    }

    private void CheckEmergencyBlocked()
    {
        _emergencyOwner?.CheckEmergencyBlocked();
        if (Volatile.Read(ref _emergencyBlocked) != 0) throw new EmergencyStopException("Notabschaltung: Codeausführung bis zur Quittierung gesperrt.");
    }
}
