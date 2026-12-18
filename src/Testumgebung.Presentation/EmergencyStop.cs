using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Instruments;
using Testumgebung.Persistence.Stations;
using Testumgebung.Domain.Processes;
using System.Collections.Concurrent;

namespace Testumgebung.Presentation;

public sealed record EmergencyStopResult(EmergencyCause Cause, EmergencyStopOptions Options,
    IReadOnlyList<string> Problems, IReadOnlyList<string> FirstAttemptProblems)
{
    public IReadOnlyList<ProcessTerminationResult> Processes { get; init; } = [];
    public IReadOnlyDictionary<string, string> FlightRecorderFiles { get; init; } = new Dictionary<string, string>();
}

/// <summary>One instance per application. Neither shutdown orchestration nor device invocation uses the pool.</summary>
public sealed class EmergencyStop(StationCoordinator coordinator,
    Func<TimeSpan, IReadOnlyList<ProcessTerminationResult>> terminateWorkers, Action<Exception> log,
    Action? prepareWorkers = null, Action? acknowledgeWorkers = null)
{
    public EmergencyStop(StationCoordinator coordinator, Action terminateWorkers, Action<Exception> log)
        : this(coordinator, _ => { terminateWorkers(); return []; }, log) { }
    private EmergencyCause? _cause;
    private EmergencyStopResult? _result;
    private readonly object _ackGate = new();
    private readonly object _logGate = new();
    private readonly Queue<Exception> _logs = new();
    private bool _logging;
    public EmergencyCause? Cause => Volatile.Read(ref _cause);
    public EmergencyStopResult? Result => Volatile.Read(ref _result);
    public IReadOnlyDictionary<string, string> FlightRecorderFiles { get; private set; } = new Dictionary<string, string>();
    public Task<EmergencyStopResult>? Completion { get; private set; }
    public bool IsActive => Cause is not null;
    public event Action? Changed;
    public Action StopHardwareHeartbeat { get; set; } = () => { };
    public Action CancelDeviceAccesses { get; set; } = () => { };
    /// <summary>Optional diagnosis, invoked only after both physical shutdown attempts, with its own deadline.</summary>
    public Action<EmergencyCause>? AfterShutdown { get; set; }
    /// <summary>Queue watchdog/diagnostic failures through the application's fault logger without blocking monitoring.</summary>
    public void LogSafetyError(Exception error) => QueueLog(error);

    public bool Trigger(EmergencyCause cause)
    {
        ArgumentNullException.ThrowIfNull(cause);
        if (Interlocked.CompareExchange(ref _cause, cause, null) is not null)
        { QueueLog(new InvalidOperationException("Weitere Notabschaltung ignoriert: " + cause)); return false; }
        var settings = StartOptions();
        var completed = new TaskCompletionSource<EmergencyStopResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Completion = completed.Task;
        Volatile.Write(ref _result, null);
        FlightRecorderFiles = new Dictionary<string, string>();
        coordinator.BeginEmergency(cause);
        try { prepareWorkers?.Invoke(); } catch (Exception ex) { QueueLog(ex); }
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
            acknowledgeWorkers?.Invoke();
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
        var safeRoundFinished = false;
        var processResults = new ConcurrentQueue<ProcessTerminationResult>();
        try
        {
            Attempt("Hardware-Herzschlag stoppen", StopHardwareHeartbeat, TimeSpan.FromSeconds(EmergencyStopOptions.PreparationBudgetSeconds), problems);
            var endings = runs.Select(run => Worker("Lauf abhängen " + run.RunId, () => run.EmergencyStop(cause))).ToArray();
            JoinAll(endings, Remaining(watch, TimeSpan.FromSeconds(EmergencyStopOptions.PreparationBudgetSeconds)), problems);
            Attempt("Gerätezugriffe abbrechen", CancelDeviceAccesses, TimeSpan.FromSeconds(EmergencyStopOptions.PreparationBudgetSeconds), problems);
            problems.AddRange(coordinator.PreemptAllEmergency(cause.ToString(), Min(TimeSpan.FromSeconds(EmergencyStopOptions.PreparationBudgetSeconds), Remaining(watch, budget))));
            var processesStarted = watch.Elapsed;
            var grace = TimeSpan.FromSeconds(options.GnadenfristProzesse);
            var processes = new[]
            {
                Worker("Externe Prozesse aller Läufe", () => RecordProcesses(coordinator.Processes.TerminateAll(grace), processResults)),
                Worker("Code-Worker", () => RecordProcesses(terminateWorkers(grace), processResults))
            };
            first = SafeRound(runs, Remaining(watch, budget), options);
            safeRoundFinished = true;
            foreach (var problem in first) QueueLog(new InvalidOperationException("Erster Abschaltversuch: " + problem));
            var processRemaining = grace + TimeSpan.FromSeconds(EmergencyStopOptions.ProcessCleanupReserveSeconds) - (watch.Elapsed - processesStarted);
            JoinAll(processes, Min(processRemaining > TimeSpan.Zero ? processRemaining : TimeSpan.Zero, Remaining(watch, budget)), problems);
            problems.AddRange(processResults.Where(result => result.Status == ProcessTerminationStatus.Error)
                .Select(result => $"{result.Name} (PID {result.ProcessId}): {result.Error}"));
            problems.AddRange(SafeRound(runs, Remaining(watch, budget), options));
        }
        catch (Exception ex) { problems.Add("Notabschaltung: " + ex.Message); }
        if (safeRoundFinished) FlightRecorderFiles = CaptureFlightRecorders(runs, cause);
        if (AfterShutdown is { } afterShutdown)
            Attempt("Notabschaltungsdiagnose", () => afterShutdown(cause), TimeSpan.FromSeconds(1.2), []);
        var result = new EmergencyStopResult(cause, options, problems.ToArray(), first) { Processes = processResults.ToArray(), FlightRecorderFiles = FlightRecorderFiles };
        Volatile.Write(ref _result, result);
        foreach (var problem in problems) QueueLog(new InvalidOperationException(problem));
        QueueLog(new InvalidOperationException($"Notabschaltung abgeschlossen: {cause}; {problems.Count} nicht bestätigte Vorgänge."));
        completion.TrySetResult(result);
        Notify();
    }

    private static IReadOnlyDictionary<string, string> CaptureFlightRecorders(IReadOnlyList<TestRun> runs, EmergencyCause cause)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            if (run.CaptureFlightRecorder("Notabschaltung", cause) is { } path) files[run.RunId] = path;
            run.CloseFlightRecorder();
        }
        return files;
    }

    private void RecordProcesses(IReadOnlyList<ProcessTerminationResult> results, ConcurrentQueue<ProcessTerminationResult> destination)
    {
        foreach (var result in results)
        {
            destination.Enqueue(result);
            var signals = string.Join("; ", result.Signals.Select(signal => $"{signal.Signal}: {(signal.Sent ? "gesendet" : "nicht verfügbar")} {signal.Detail}"));
            QueueLog(new InvalidOperationException($"Prozess {result.Name} (PID {result.ProcessId}): {result.Status}; {signals}; {result.Error}"));
        }
    }

    private IReadOnlyList<string> SafeRound(IReadOnlyList<TestRun> runs, TimeSpan remaining, EmergencyStopOptions options)
    {
        var budget = Min(remaining, coordinator.ShutdownRoundBudget + TimeSpan.FromSeconds(EmergencyStopOptions.ShutdownRoundReserveSeconds));
        var deviceBudget = Min(remaining, TimeSpan.FromSeconds(options.JeGeraet));
        var problems = new List<string>();
        IReadOnlyList<string> pooled = [];
        var poolCompleted = 0;
        var pool = Worker("Geräte aller Prüfplätze", () =>
        {
            pooled = coordinator.SafeStateAllEmergency(budget, deviceBudget);
            Volatile.Write(ref poolCompleted, 1);
        });
        var simulations = runs.SelectMany(run => run.Options.Hardware?.Bindings ?? []).Select(binding => binding.Adapter)
            .OfType<Testumgebung.Hardware.SimulationAdapter>().Distinct()
            .Where(adapter => !coordinator.Pool.ContainsAdapter(adapter))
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
