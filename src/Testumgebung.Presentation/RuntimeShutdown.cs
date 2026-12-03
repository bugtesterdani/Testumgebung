namespace Testumgebung.Presentation;

public sealed record ShutdownResult(bool Incomplete, IReadOnlyList<string> Problems);

/// <summary>Begrenzte Abschaltung; auch synchron blockierende Aufrufe laufen außerhalb des UI-Threads.</summary>
public sealed class RuntimeShutdown(Action abort, Func<Task> completion, Func<Task<IReadOnlyList<string>>> safeState,
    Func<Task> cleanup, TimeSpan? abortBudget = null, TimeSpan? safetyBudget = null, TimeSpan? cleanupBudget = null,
    Testumgebung.Contracts.EmergencyStopOptions? settings = null)
{
    private readonly Testumgebung.Contracts.EmergencyStopOptions _settings = settings ?? new();
    public async Task<ShutdownResult> RunAsync(Task force, Action<string> status)
    {
        var problems = new List<string>();
        try { abort(); } catch (Exception ex) { problems.Add("Abbruch: " + ex.Message); }
        var abortTime = abortBudget ?? TimeSpan.FromSeconds(_settings.AbbruchHoechstdauer);
        Report(status, $"Warte auf Abbruch und Speicherung (höchstens {abortTime.TotalSeconds:0.#} s) …", problems);
        var waiting = AttemptAsync(async () => { await completion().ConfigureAwait(false); return Array.Empty<string>(); },
            abortTime, "Abschluss");
        var winner = await Task.WhenAny(waiting, force, Task.Delay(abortTime));
        var incomplete = winner != waiting;
        if (incomplete) problems.Add("Abschluss nicht bestätigt; Abschaltung wird trotzdem ausgeführt.");
        else
        {
            var completionErrors = await waiting;
            problems.AddRange(completionErrors);
            incomplete = completionErrors.Count > 0;
        }
        Report(status, "Geräte werden in den sicheren Zustand gebracht …", problems);
        var safety = await AttemptAsync(async () =>
        {
            var errors = await safeState().ConfigureAwait(false);
            return errors;
        }, safetyBudget ?? TimeSpan.FromSeconds(_settings.JeGeraet + 1), "Sicherer Zustand");
        problems.AddRange(safety);
        Report(status, "Anwendungsdienste werden beendet …", problems);
        var cleanErrors = await AttemptAsync(async () => { await cleanup().ConfigureAwait(false); return Array.Empty<string>(); },
            cleanupBudget ?? TimeSpan.FromSeconds(_settings.GnadenfristProzesse + 1), "Bereinigung");
        problems.AddRange(cleanErrors);
        return new(incomplete || cleanErrors.Count > 0 || safety.Count > 0, problems);
    }

    private static void Report(Action<string> status, string text, List<string> problems)
    {
        try { status(text); } catch (Exception ex) { problems.Add("Statusanzeige: " + ex.Message); }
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
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var limit = budget ?? TimeSpan.FromSeconds(3);
        // A blocked log destination must not prevent the independent shutdown attempt.
        Thread? logger = cause is null ? null : new Thread(() => LogSilently(log, cause)) { IsBackground = true };
        logger?.Start();
        var thread = new Thread(() =>
        {
            try
            {
                var problems = safeState().GetAwaiter().GetResult();
                foreach (var problem in problems) LogSilently(log, new InvalidOperationException(problem));
                if (problems.Count == 0) LogSilently(log, new InvalidOperationException("Notabschaltversuch beendet: keine Abschaltfehler gemeldet."));
            }
            catch (Exception ex) { LogSilently(log, ex); }
        }) { IsBackground = true, Name = "Notabschaltung" };
        thread.Start();
        var stopped = thread.Join(Remaining(limit, elapsed.Elapsed));
        if (logger is not null) stopped = logger.Join(Remaining(limit, elapsed.Elapsed)) && stopped;
        if (!stopped) new Thread(() => LogSilently(log, new TimeoutException("Notabschaltversuch: Gesamtzeitlimit überschritten."))) { IsBackground = true }.Start();
        return stopped;
    }

    private static TimeSpan Remaining(TimeSpan budget, TimeSpan elapsed) => elapsed < budget ? budget - elapsed : TimeSpan.Zero;
    private static void LogSilently(Action<Exception> log, Exception error) { try { log(error); } catch { } }
}
