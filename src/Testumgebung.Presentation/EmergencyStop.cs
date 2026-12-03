using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation;

public sealed record EmergencyStopResult(EmergencyCause Cause, EmergencyStopOptions Options,
    IReadOnlyList<string> Problems, IReadOnlyList<string> FirstAttemptProblems);

/// <summary>One instance per application. Neither shutdown orchestration nor device invocation uses the pool.</summary>
public sealed class EmergencyStop(StationCoordinator coordinator, Action terminateWorkers, Action<Exception> log)
{
    private EmergencyCause? _cause;
    private EmergencyStopResult? _result;
    private readonly object _ackGate = new();
    private readonly object _logGate = new();
    private readonly Queue<Exception> _logs = new();
    private bool _logging;
    public EmergencyCause? Cause => Volatile.Read(ref _cause);
    public EmergencyStopResult? Result => Volatile.Read(ref _result);
    public Task<EmergencyStopResult>? Completion { get; private set; }
    public bool IsActive => Cause is not null;
    public event Action? Changed;
    public Action StopHardwareHeartbeat { get; set; } = () => { };
    public Action CancelDeviceAccesses { get; set; } = () => { };

    public bool Trigger(EmergencyCause cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        if (Interlocked.CompareExchange(ref _cause, cause, null) is not null)
        { QueueLog(new InvalidOperationException("Weitere Notabschaltung ignoriert: " + cause)); return false; }
        var settings = StartOptions();
        var completed = new TaskCompletionSource<EmergencyStopResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Completion = completed.Task;
        Volatile.Write(ref _result, null);
        coordinator.BeginEmergency(cause);
        var runs = coordinator.EmergencyRuns.FenceAll(cause);
        QueueLog(new InvalidOperationException("Notabschaltung: " + cause));
        Notify();
        new Thread(() => Execute(cause, settings, runs, completed)) { IsBackground = true, Name = "PC-Notabschaltung" }.Start();
        return true;
    }

    private EmergencyStopOptions StartOptions()
    {
        var options = coordinator.EmergencyRuns.Snapshot().FirstOrDefault(run => run.IsExecuting)?.Options.EmergencyStop
           ?? coordinator.EmergencySettings with { };
        try { options.Validate(); return options; }
        catch (ArgumentException ex) { QueueLog(ex); return new(); }
    }
    public EmergencyStopOptions SnapshotOptions() => StartOptions();

    public bool Acknowledge(string user, string reason)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(reason)) return false;
        lock (_ackGate)
        {
            if (Cause is not { } cause || Result is not { } result || !ReferenceEquals(result.Cause, cause)) return false;
            coordinator.AcknowledgeEmergency(cause, user, reason);
            QueueLog(new InvalidOperationException($"Notabschaltung PC-weit quittiert durch {user.Trim()}; Grund: {reason.Trim()}; {cause}"));
            Interlocked.CompareExchange(ref _cause, null, cause);
        }
        Notify();
        return true;
    }

    private void Execute(EmergencyCause cause, EmergencyStopOptions options, IReadOnlyList<TestRun> runs,
        TaskCompletionSource<EmergencyStopResult> completion)
    {
        using var scope = HardwareExecution.EnterEmergency();
        var watch = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(options.Gesamtbudget);
        var problems = new List<string>();
        IReadOnlyList<string> first = [];
        try
        {
            Attempt("Hardware-Herzschlag stoppen", StopHardwareHeartbeat, TimeSpan.FromSeconds(1), problems);
            var endings = runs.Select(run => Worker("Lauf abhängen " + run.RunId, () => run.EmergencyStop(cause))).ToArray();
            JoinAll(endings, Remaining(watch, TimeSpan.FromSeconds(1)), problems);
            Attempt("Gerätezugriffe abbrechen", CancelDeviceAccesses, TimeSpan.FromSeconds(1), problems);
            var processesStarted = watch.Elapsed;
            var processes = runs.Select(run => Worker("Prozesssitzung " + run.RunId, run.TerminateEmergencyProcesses)).Append(Worker("Code-Worker", terminateWorkers)).ToArray();
            first = SafeRound(runs, Remaining(watch, budget), options);
            foreach (var problem in first) QueueLog(new InvalidOperationException("Erster Abschaltversuch: " + problem));
            var grace = TimeSpan.FromSeconds(options.GnadenfristProzesse) - (watch.Elapsed - processesStarted);
            if (grace > TimeSpan.Zero) Thread.Sleep(Min(grace, Remaining(watch, budget)));
            JoinAll(processes, TimeSpan.Zero, problems);
            problems.AddRange(SafeRound(runs, Remaining(watch, budget), options));
        }
        catch (Exception ex) { problems.Add("Notabschaltung: " + ex.Message); }
        var result = new EmergencyStopResult(cause, options, problems.ToArray(), first);
        Volatile.Write(ref _result, result);
        foreach (var problem in problems) QueueLog(new InvalidOperationException(problem));
        QueueLog(new InvalidOperationException($"Notabschaltung abgeschlossen: {cause}; {problems.Count} nicht bestätigte Vorgänge."));
        completion.TrySetResult(result);
        Notify();
    }

    private IReadOnlyList<string> SafeRound(IReadOnlyList<TestRun> runs, TimeSpan remaining, EmergencyStopOptions options)
    {
        var budget = Min(remaining, TimeSpan.FromSeconds(options.JeGeraet + 0.1));
        var deviceBudget = Min(remaining, TimeSpan.FromSeconds(options.JeGeraet));
        var problems = new List<string>();
        IReadOnlyList<string> pooled = [];
        var poolCompleted = 0;
        var pool = Worker("Geräte aller Prüfplätze", () =>
        {
            pooled = coordinator.SafeStateAllEmergency(deviceBudget, deviceBudget);
            Volatile.Write(ref poolCompleted, 1);
        });
        var simulations = runs.SelectMany(run => run.Options.Hardware?.Bindings ?? []).Select(binding => binding.Adapter)
            .OfType<Testumgebung.Hardware.SimulationAdapter>().Distinct()
            .Select(adapter => Worker(adapter.Name, () => adapter.SafeStateAsync(default).GetAwaiter().GetResult())).ToArray();
        JoinAll(simulations.Prepend(pool), budget, problems);
        problems.AddRange(pooled);
        if (Volatile.Read(ref poolCompleted) == 0)
            problems.AddRange(coordinator.EmergencyDeviceNames.Select(name => $"{name}: Geräteabschaltung nicht bestätigt; Abschaltauftrag nicht rechtzeitig abgeschlossen."));
        return problems;
    }

    private EmergencyWorker Worker(string name, Action action) => new(name, action, QueueLog);
    private void Attempt(string name, Action action, TimeSpan budget, List<string> problems) => JoinAll([Worker(name, action)], budget, problems);
    private static void JoinAll(IEnumerable<EmergencyWorker> workers, TimeSpan budget, List<string> problems)
    {
        var watch = Stopwatch.StartNew();
        foreach (var worker in workers)
            if (worker.Join(Remaining(watch, budget)) is { } problem) problems.Add(problem);
    }
    private static TimeSpan Remaining(Stopwatch watch, TimeSpan budget) => watch.Elapsed < budget ? budget - watch.Elapsed : TimeSpan.Zero;
    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
    private void Notify() => Worker("Notabschaltanzeige", () => Changed?.Invoke());

    private void QueueLog(Exception error)
    {
        lock (_logGate)
        {
            _logs.Enqueue(error);
            if (_logging) return;
            _logging = true;
        }
        new Thread(() =>
        {
            while (true)
            {
                Exception next;
                lock (_logGate)
                {
                    if (_logs.Count == 0) { _logging = false; return; }
                    next = _logs.Dequeue();
                }
                try { log(next); } catch (Exception) { }
            }
        }) { IsBackground = true, Name = "Notabschaltprotokoll" }.Start();
    }
}
