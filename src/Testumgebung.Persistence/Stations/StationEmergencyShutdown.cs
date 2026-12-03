using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public sealed partial class StationCoordinator
{
    /// <summary>No Task.Run, async timers or pool continuations: invoke every adapter on its own emergency thread.</summary>
    public IReadOnlyList<string> SafeStateAllEmergency(TimeSpan? budget = null)
    {
        var limit = budget ?? TimeSpan.FromMilliseconds(2500);
        var elapsed = Stopwatch.StartNew();
        var setup = Setup;
        var workers = new List<(string Name, Thread Thread, Func<string?> Problem)>();
        foreach (var (key, adapter) in Pool.Adapters)
        {
            if (adapter is not ISafeStateAdapter safe || !Pool.TryBeginShutdown(key, safe)) continue;
            var name = setup.Device(key.Contains('/') ? key[(key.IndexOf('/') + 1)..] : key)?.Name ?? key;
            string? problem = null;
            var worker = new Thread(() =>
            {
                using var scope = HardwareExecution.EnterEmergency();
                using var deadline = new CancellationTokenSource(limit);
                try { safe.SafeStateAsync(deadline.Token).GetAwaiter().GetResult(); }
                catch (Exception ex) { problem = $"{name}: Notabschaltung nicht bestätigt – {ex.Message}"; }
                finally { Pool.EndShutdown(key); }
            }) { IsBackground = true, Name = "Notabschaltung " + key };
            try { worker.Start(); workers.Add((name, worker, () => problem)); }
            catch (Exception ex) { Pool.EndShutdown(key); workers.Add((name, worker, () => ex.Message)); }
        }
        var problems = new List<string>();
        foreach (var worker in workers)
        {
            var remaining = elapsed.Elapsed < limit ? limit - elapsed.Elapsed : TimeSpan.Zero;
            if ((worker.Thread.ThreadState & System.Threading.ThreadState.Unstarted) != 0)
                problems.Add($"{worker.Name}: Notabschaltthread nicht gestartet – {worker.Problem()}");
            else if (!worker.Thread.Join(remaining)) problems.Add($"{worker.Name}: Notabschaltung – Gesamtzeitlimit überschritten.");
            else if (worker.Problem() is { } problem) problems.Add(problem);
        }
        return problems;
    }
}
