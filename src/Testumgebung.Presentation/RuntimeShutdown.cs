namespace Testumgebung.Presentation;

public sealed record ShutdownResult(bool Incomplete, IReadOnlyList<string> Problems);

/// <summary>Begrenzte Abschaltung; auch synchron blockierende Aufrufe laufen außerhalb des UI-Threads.</summary>
public sealed class RuntimeShutdown(Action abort, Func<Task> completion, Func<Task<IReadOnlyList<string>>> safeState,
    Func<Task> cleanup, TimeSpan? abortBudget = null, TimeSpan? safetyBudget = null, TimeSpan? cleanupBudget = null)
{
    public async Task<ShutdownResult> RunAsync(Task force, Action<string> status)
    {
        var problems = new List<string>();
        try { abort(); } catch (Exception ex) { problems.Add("Abbruch: " + ex.Message); }
        status("Warte auf Abbruch und Speicherung (höchstens 30 s) …");
        var waiting = AttemptAsync(async () => { await completion().ConfigureAwait(false); return Array.Empty<string>(); },
            abortBudget ?? TimeSpan.FromSeconds(30), "Abschluss");
        var winner = await Task.WhenAny(waiting, force, Task.Delay(abortBudget ?? TimeSpan.FromSeconds(30)));
        var incomplete = winner != waiting;
        if (incomplete) problems.Add("Abschluss nicht bestätigt; Abschaltung wird trotzdem ausgeführt.");
        else problems.AddRange(await waiting);
        status("Geräte werden in den sicheren Zustand gebracht …");
        var safety = await AttemptAsync(async () =>
        {
            var errors = await safeState().ConfigureAwait(false);
            return errors;
        }, safetyBudget ?? TimeSpan.FromSeconds(6), "Sicherer Zustand");
        problems.AddRange(safety);
        status("Anwendungsdienste werden beendet …");
        var cleanErrors = await AttemptAsync(async () => { await cleanup().ConfigureAwait(false); return Array.Empty<string>(); },
            cleanupBudget ?? TimeSpan.FromSeconds(3), "Bereinigung");
        problems.AddRange(cleanErrors);
        return new(incomplete || cleanErrors.Count > 0 || safety.Count > 0, problems);
    }

    private static async Task<IReadOnlyList<string>> AttemptAsync(Func<Task<IReadOnlyList<string>>> operation, TimeSpan budget, string label)
    {
        var task = Task.Run(async () =>
        {
            try { return await operation().ConfigureAwait(false); }
            catch (Exception ex) { return (IReadOnlyList<string>)new[] { label + ": " + ex.Message }; }
        });
        try { return await task.WaitAsync(budget).ConfigureAwait(false); }
        catch (TimeoutException) { return new[] { label + ": Zeitlimit überschritten." }; }
    }

    /// <summary>Eigener Thread: auch bei blockierter UI/Threadpool spätestens nach dem Gesamtbudget zurückkehren.</summary>
    public static bool Emergency(Func<Task<IReadOnlyList<string>>> safeState, Action<Exception> log,
        Exception? cause = null, TimeSpan? budget = null)
    {
        var thread = new Thread(() =>
        {
            try
            {
                if (cause is not null) log(cause);
                foreach (var problem in safeState().GetAwaiter().GetResult()) log(new InvalidOperationException(problem));
            }
            catch (Exception ex) { try { log(ex); } catch { /* Kein zweiter Fehler im Absturzpfad. */ } }
        }) { IsBackground = true, Name = "Notabschaltung" };
        thread.Start();
        return thread.Join(budget ?? TimeSpan.FromSeconds(3));
    }
}
