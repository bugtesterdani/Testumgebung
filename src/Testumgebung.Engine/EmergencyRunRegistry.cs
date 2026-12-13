using System.Collections.Concurrent;
using Testumgebung.Contracts;

namespace Testumgebung.Engine;

/// <summary>Application-owned registry; weak entries do not retain completed runs or their waveform histories.</summary>
public sealed class EmergencyRunRegistry
{
    public Testumgebung.Workers.ProcessCatalog Processes { get; } = new();
    private readonly ConcurrentDictionary<long, WeakReference<TestRun>> _runs = new();
    private long _next;
    private long _epoch;
    internal long Epoch => Volatile.Read(ref _epoch);
    private EmergencyCause? _cause;
    public event Action<RunSafetyIncident>? SafetyIncident;
    internal void ReportSafetyIncident(RunSafetyIncident incident)
    {
        try { SafetyIncident?.Invoke(incident); }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Sicherheitsdiagnose: " + ex.Message); }
    }

    public void Register(TestRun run)
    {
        run.EmergencyEpoch = Epoch;
        var id = Interlocked.Increment(ref _next);
        _runs[id] = new(run);
        if ((id & 127) == 0) Snapshot();
        if (Volatile.Read(ref _cause) is { } cause) run.FenceEmergency(cause);
    }

    public IReadOnlyList<TestRun> Snapshot()
    {
        var live = new List<TestRun>();
        // ConcurrentDictionary enumeration does not acquire all segment locks (unlike ToArray).
        foreach (var pair in _runs)
            if (pair.Value.TryGetTarget(out var run) && !run.IsFinished) live.Add(run);
            else _runs.TryRemove(pair.Key, out _);
        return live;
    }

    public IReadOnlyList<TestRun> FenceAll(EmergencyCause cause)
    {
        Volatile.Write(ref _cause, cause);
        Interlocked.Increment(ref _epoch);
        var runs = Snapshot();
        foreach (var run in runs) run.FenceEmergency(cause);
        return runs;
    }

    public void Acknowledge(EmergencyCause cause) => Interlocked.CompareExchange(ref _cause, null, cause);
}
