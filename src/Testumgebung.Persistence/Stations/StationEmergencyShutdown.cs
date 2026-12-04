using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed partial class StationCoordinator
{
    /// <summary>No Task.Run, async timers or pool continuations: invoke every adapter on its own emergency thread.</summary>
    public IReadOnlyList<string> SafeStateAllEmergency(TimeSpan? budget = null, TimeSpan? deviceBudget = null)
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
                try { safe.SafeStateAsync(deadline.Token).GetAwaiter().GetResult(); }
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
        Stopwatch elapsed, TimeSpan deadline, List<string> problems)
    {
        foreach (var worker in workers)
        {
            var remaining = elapsed.Elapsed < deadline ? deadline - elapsed.Elapsed : TimeSpan.Zero;
            if ((worker.Thread.ThreadState & System.Threading.ThreadState.Unstarted) != 0)
                problems.Add($"{worker.Name}: Notabschaltthread nicht gestartet – {worker.Problem()}");
            else if (!worker.Thread.Join(remaining))
            {
                problems.Add($"{worker.Name}: Notabschaltung – Zeitlimit ({deadline.TotalSeconds:0.#} s), Abschaltung nicht bestätigt.");
                new Thread(() =>
                {
                    worker.Thread.Join();
                    Trace.TraceWarning($"{worker.Name}: Notabschaltung nach Zeitlimit nachträglich beendet; {worker.Problem() ?? "Abschluss nachträglich bestätigt"}.");
                }) { IsBackground = true, Name = "Späte Notabschaltung" }.Start();
            }
            else if (worker.Problem() is { } problem) problems.Add(problem);
        }
    }
}
