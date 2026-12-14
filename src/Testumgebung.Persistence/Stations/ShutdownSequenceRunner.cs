using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Instruments;

namespace Testumgebung.Persistence.Stations;

public enum ShutdownStepStatus { Bestaetigt, Fehler, Zeitlimit, Uebersprungen }
public sealed record ShutdownStepResult(string Station, ShutdownStep Step, ShutdownStepStatus Status, double? Messwert, string? Message)
{
    public TimeSpan Duration { get; init; }
    public bool WouldEscalate => !Confirmed && Step.BeiFehler == ShutdownFailureAction.Notabschaltung;
    public bool Confirmed => Status is ShutdownStepStatus.Bestaetigt or ShutdownStepStatus.Uebersprungen;
    public override string ToString() => $"Abschaltsequenz {Station}: {Step.Description} – {Status}" +
        (Messwert is { } value ? $"; Messwert {value:G17}" : "") + (Message is null ? "" : "; " + Message);
}

/// <summary>One independent thread per step; neither a synchronous driver entry nor an ignored token can hold up later groups.</summary>
public sealed class ShutdownSequenceRunner(Func<ShutdownStep, CancellationToken, Action<double>, double?> execute,
    Action<ShutdownStepResult>? report = null, Func<ShutdownStep, bool>? skip = null)
{
    public Task<IReadOnlyList<ShutdownStepResult>> RunAsync(string station, ShutdownSequence sequence, CancellationToken token = default)
        => Task.Run(() => Run(station, sequence, false, token), CancellationToken.None);

    public IReadOnlyList<ShutdownStepResult> Run(string station, ShutdownSequence sequence, bool emergency,
        CancellationToken token = default, TimeSpan? totalBudget = null)
    {
        var elapsed = Stopwatch.StartNew();
        var results = new List<ShutdownStepResult>();
        foreach (var group in sequence.Schritte.GroupBy(step => step.Gruppe).OrderBy(group => group.Key))
        {
            var workers = group.Select(step => Start(station, step, emergency, token, Remaining(totalBudget, elapsed))).ToArray();
            foreach (var worker in workers)
            {
                var result = Finish(station, worker) with { Duration = worker.Elapsed.Elapsed };
                results.Add(result);
                try { report?.Invoke(result); }
                catch (Exception ex) { Trace.TraceWarning("Abschaltdiagnose: " + ex.Message); }
            }
        }
        return results;
    }

    private sealed class Work(ShutdownStep step, TimeSpan budget)
    {
        internal readonly ShutdownStep Step = step;
        internal readonly TimeSpan Budget = budget;
        internal readonly Stopwatch Elapsed = Stopwatch.StartNew();
        internal Thread? Thread;
        internal CancellationTokenSource? Stop;
        internal ShutdownStepResult? Result;
        private object? _value;
        internal double? Value
        {
            get => Volatile.Read(ref _value) is double value ? value : null;
            set => Volatile.Write(ref _value, value is { } number && double.IsFinite(number) ? number : null);
        }
    }

    private Work Start(string station, ShutdownStep step, bool emergency, CancellationToken token, TimeSpan remaining)
    {
        var work = new Work(step, TimeSpan.FromSeconds(Math.Max(0, Math.Min(step.Zeitbudget, remaining.TotalSeconds))));
        if (skip?.Invoke(step) == true)
        { work.Result = new(station, step, ShutdownStepStatus.Uebersprungen, null, "Gemeinsames Gerät wird von einem anderen laufenden Prüfplatz verwendet."); return work; }
        if (work.Budget <= TimeSpan.Zero)
        { work.Result = new(station, step, ShutdownStepStatus.Zeitlimit, null, "Gesamtbudget ausgeschöpft."); return work; }
        var stop = work.Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(work.Budget);
        work.Thread = new Thread(() =>
        {
            using var scope = emergency ? HardwareExecution.EnterEmergency() : null;
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                work.Value = execute(step, stop.Token, value => work.Value = value);
                stop.Token.ThrowIfCancellationRequested();
                work.Result = new(station, step, ShutdownStepStatus.Bestaetigt, work.Value, null);
            }
            catch (Exception ex)
            { work.Result = new(station, step, ex is OperationCanceledException or TimeoutException ? ShutdownStepStatus.Zeitlimit : ShutdownStepStatus.Fehler, work.Value, ex.Message); }
            finally { work.Elapsed.Stop(); stop.Dispose(); }
        }) { IsBackground = true, Name = "Abschaltsequenz " + station + " " + step.Description };
        try { work.Thread.Start(); }
        catch (Exception ex) { stop.Dispose(); work.Thread = null; work.Result = new(station, step, ShutdownStepStatus.Fehler, null, ex.Message); }
        return work;
    }

    private static ShutdownStepResult Finish(string station, Work work)
    {
        if (work.Thread is null) return work.Result!;
        var remaining = work.Budget > work.Elapsed.Elapsed ? work.Budget - work.Elapsed.Elapsed : TimeSpan.Zero;
        if (work.Thread.Join(remaining)) return work.Elapsed.Elapsed <= work.Budget ? work.Result! :
            new(station, work.Step, ShutdownStepStatus.Zeitlimit, work.Value, "Schritt erst nach seinem Zeitbudget zurückgekehrt.");
        new Thread(() => { try { work.Stop!.Cancel(); } catch (ObjectDisposedException) { } catch (Exception ex) { Trace.TraceWarning(ex.Message); } })
            { IsBackground = true, Name = "Abschaltschritt abbrechen" }.Start();
        new Thread(() => { work.Thread.Join(); Trace.TraceWarning("Abschaltschritt nach Zeitlimit: " + work.Result); })
            { IsBackground = true, Name = "Später Abschaltschritt" }.Start();
        return new(station, work.Step, ShutdownStepStatus.Zeitlimit, work.Value, $"Zeitlimit {work.Budget.TotalSeconds:0.###} s; Zustand nicht bestätigt.");
    }

    private static TimeSpan Remaining(TimeSpan? limit, Stopwatch elapsed)
        => limit is not { } budget ? TimeSpan.FromHours(1) : budget > elapsed.Elapsed ? budget - elapsed.Elapsed : TimeSpan.Zero;

    internal static double? Execute(ShutdownStep step, IHardwareAdapter? adapter, string channel, CancellationToken token,
        Action<double>? measured = null, Action? checkAccess = null, ResourceBinding? writeBinding = null, Func<ISafeStateAdapter, CancellationToken, Task>? applySafeState = null)
    {
        token.ThrowIfCancellationRequested();
        checkAccess?.Invoke();
        switch (step.Art)
        {
            case ShutdownStepKind.GeraetSicher:
                if (adapter is not ISafeStateAdapter safe) throw new InvalidOperationException("Gerät unterstützt keinen bestätigbaren sicheren Zustand.");
                ApplySafeState(safe, token, applySafeState); return null;
            case ShutdownStepKind.Setzen:
                WriteOutput(adapter!, channel, step.Wert, token, writeBinding); return null;
            case ShutdownStepKind.Warten:
                Wait(step.Dauer, token); return null;
            default:
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    checkAccess?.Invoke();
                    var value = adapter!.ReadAsync(channel, token).GetAwaiter().GetResult();
                    measured?.Invoke(value);
                    token.ThrowIfCancellationRequested();
                    checkAccess?.Invoke();
                    if (!double.IsFinite(value)) throw new InvalidOperationException($"Messwert {value}: nicht endlich.");
                    if (Matches(step, value)) return value;
                    if (step.Art == ShutdownStepKind.Pruefen) throw new InvalidOperationException($"Messwert {value:G17}: Bedingung {step.Bedingung} {step.Wert:G17} nicht erfüllt.");
                    Wait(step.Intervall, token);
                }
        }
    }

    private static void ApplySafeState(ISafeStateAdapter adapter, CancellationToken token, Func<ISafeStateAdapter, CancellationToken, Task>? apply)
        => (apply?.Invoke(adapter, token) ?? adapter.SafeStateAsync(token)).GetAwaiter().GetResult();

    private static void WriteOutput(IHardwareAdapter adapter, string channel, double value, CancellationToken token, ResourceBinding? binding)
        => (binding?.WriteAsync(value, token) ?? adapter.WriteAsync(channel, value, token)).GetAwaiter().GetResult();

    private static void Wait(double seconds, CancellationToken token)
    {
        if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(seconds))) token.ThrowIfCancellationRequested();
    }
    internal static bool Matches(ShutdownStep step, double value) => step.Bedingung switch
    {
        "<" => value < step.Wert, "<=" => value <= step.Wert, ">" => value > step.Wert, ">=" => value >= step.Wert,
        "=" => Math.Abs(value - step.Wert) <= step.Toleranz,
        _ => throw new InvalidOperationException("Unbekannte Messbedingung.")
    };
}
