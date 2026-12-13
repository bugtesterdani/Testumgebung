using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed partial class StationCoordinator
{
    /// <summary>Interrupt each device independently, even if a native close operation itself blocks.</summary>
    public IReadOnlyList<string> PreemptAllEmergency(string reason, TimeSpan? budget = null)
    {
        var limit = budget ?? TimeSpan.FromSeconds(1);
        if (limit < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
        var elapsed = Stopwatch.StartNew();
        var setup = Setup;
        var workers = new List<(string Name, Thread Thread, Func<string?> Problem)>();
        foreach (var (key, adapter) in Pool.Adapters)
        {
            if (adapter is not IPreemptibleAdapter preemptible) continue;
            var name = setup.Device(key.Contains('/') ? key[(key.IndexOf('/') + 1)..] : key)?.Name ?? key;
            string? problem = null;
            var worker = new Thread(() =>
            {
                using var scope = HardwareExecution.EnterEmergency();
                try { preemptible.Preempt(reason); }
                catch (Exception ex) { problem = $"{name} ({key}): Gerätezugriff nicht unterbrochen – {ex.Message}"; }
            }) { IsBackground = true, Name = "Gerätezugriff abbrechen " + key };
            try { worker.Start(); }
            catch (Exception ex) { problem = ex.Message; }
            workers.Add(($"{name} ({key})", worker, () => problem));
        }
        var problems = new List<string>();
        CollectEmergencyProblems(workers, elapsed, limit, problems, "Gerätezugriff unterbrechen");
        return problems;
    }

    /// <summary>No Task.Run, async timers or pool continuations: invoke every adapter on its own emergency thread.</summary>
    public IReadOnlyList<string> SafeStateAllEmergency(TimeSpan? budget = null, TimeSpan? deviceBudget = null)
    {
        var setup = Setup;
        var limit = budget ?? TimeSpan.FromSeconds(setup.Sicherheit.Notabschaltung.Gesamtbudget);
        if (limit < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
        if (deviceBudget is { } perDevice && (perDevice < TimeSpan.Zero || perDevice > TimeSpan.FromHours(1))) throw new ArgumentOutOfRangeException(nameof(deviceBudget));
        if (!setup.Stations.Any(station => station.Abschaltsequenz is not null)) return SafeStateRemainingEmergency(limit, deviceBudget);
        var covered = setup.Stations.SelectMany(station => station.Resources.Select(resource => setup.Device(resource.Device)).OfType<DeviceConfig>()
            .Select(device => DevicePool.InstanceKey(device, station.Name))).ToHashSet(StringComparer.Ordinal);
        var watch = Stopwatch.StartNew();
        var problems = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var workers = setup.Stations.Select(station => new Thread(() =>
        {
            foreach (var problem in SafeStateStationEmergency(station.Name, limit)) problems.Enqueue(problem);
        }) { IsBackground = true, Name = "Abschaltsequenz " + station.Name }).ToList();
        workers.Add(new Thread(() =>
        {
            try { foreach (var problem in SafeStateRemainingEmergency(limit, deviceBudget, covered)) problems.Enqueue(problem); }
            catch (Exception ex) { problems.Enqueue("Übrige Geräte: " + ex.Message); }
        }) { IsBackground = true, Name = "Übrige Geräte abschalten" });
        foreach (var worker in workers)
            try { worker.Start(); } catch (Exception ex) { problems.Enqueue(worker.Name + ": " + ex.Message); }
        foreach (var worker in workers)
            if ((worker.ThreadState & System.Threading.ThreadState.Unstarted) == 0 && !worker.Join(limit > watch.Elapsed ? limit - watch.Elapsed : TimeSpan.Zero)) problems.Enqueue(worker.Name + ": Zeitlimit; nicht bestätigt.");
        return problems.ToArray();
    }

    private IReadOnlyList<string> SafeStateRemainingEmergency(TimeSpan? budget = null, TimeSpan? deviceBudget = null,
        IReadOnlySet<string>? keys = null, bool include = false)
    {
        var limit = budget ?? TimeSpan.FromSeconds(Setup.Sicherheit.Notabschaltung.Gesamtbudget);
        var perDevice = deviceBudget ?? TimeSpan.FromSeconds(Setup.Sicherheit.Notabschaltung.JeGeraet);
        if (limit < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(budget));
        if (perDevice < TimeSpan.Zero || perDevice > TimeSpan.FromHours(1)) throw new ArgumentOutOfRangeException(nameof(deviceBudget));
        if (perDevice > limit) perDevice = limit;
        var elapsed = Stopwatch.StartNew();
        var setup = Setup;
        var workers = new List<(string Name, Thread Thread, Func<string?> Problem)>();
        var problems = new List<string>();
        foreach (var (key, adapter) in Pool.Adapters)
        {
            if (keys is not null && keys.Contains(key) != include) continue;
            var name = setup.Device(key.Contains('/') ? key[(key.IndexOf('/') + 1)..] : key)?.Name ?? key;
            if (adapter is not ISafeStateAdapter safe)
            { problems.Add($"{name}: Adapter unterstützt keinen bestätigbaren sicheren Zustand."); continue; }
            if (!Pool.TryBeginShutdown(key, safe))
            { problems.Add($"{name}: Geräteinstanz zwischenzeitlich ersetzt; sicherer Zustand nicht bestätigt."); continue; }
            string? problem = null;
            var worker = new Thread(() =>
            {
                using var scope = HardwareExecution.EnterEmergency();
                using var deadline = new CancellationTokenSource(perDevice);
                try { safe.SafeStateAsync(deadline.Token).GetAwaiter().GetResult(); Pool.Outputs.ConfirmSafe(key); }
                catch (Exception ex) { problem = $"{name}: Notabschaltung nicht bestätigt – {ex.Message}"; }
                finally { Pool.EndShutdown(key); }
            }) { IsBackground = true, Name = "Notabschaltung " + key };
            try { worker.Start(); workers.Add((name, worker, () => problem)); }
            catch (Exception ex) { Pool.EndShutdown(key); workers.Add((name, worker, () => ex.Message)); }
        }
        CollectEmergencyProblems(workers, elapsed, perDevice, problems);
        return problems;
    }

    private static void CollectEmergencyProblems(IEnumerable<(string Name, Thread Thread, Func<string?> Problem)> workers,
        Stopwatch elapsed, TimeSpan deadline, List<string> problems, string operation = "Notabschaltung")
    {
        foreach (var worker in workers)
        {
            var remaining = elapsed.Elapsed < deadline ? deadline - elapsed.Elapsed : TimeSpan.Zero;
            if ((worker.Thread.ThreadState & System.Threading.ThreadState.Unstarted) != 0)
                problems.Add($"{worker.Name}: {operation} – Thread nicht gestartet – {worker.Problem()}");
            else if (!worker.Thread.Join(remaining))
            {
                problems.Add($"{worker.Name}: {operation} – Zeitlimit ({deadline.TotalSeconds:0.#} s), Vorgang nicht bestätigt.");
                new Thread(() =>
                {
                    worker.Thread.Join();
                    Trace.TraceWarning($"{worker.Name}: {operation} nach Zeitlimit nachträglich beendet; {worker.Problem() ?? "Abschluss nachträglich bestätigt"}.");
                }) { IsBackground = true, Name = "Späte Notabschaltung" }.Start();
            }
            else if (worker.Problem() is { } problem) problems.Add(problem);
        }
    }
}
