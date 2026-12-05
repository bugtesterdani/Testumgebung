using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Domain.Processes;

namespace Testumgebung.Workers;

internal interface IProcessTerminationTarget
{
    string Key { get; }
    string Name { get; }
    string SignalHost { get; }
    int GroupId { get; }
    int HostId { get; }
    IReadOnlyList<Process> CaptureProcesses();
    void BeginTermination();
    void EndTermination();
    void Interrupt();
    void Stop();
}

/// <summary>One deadline for the entire snapshot; no pool timers and no waits on stdin writers.</summary>
internal sealed class ProcessTerminationBatch(IReadOnlyList<IProcessTerminationTarget> targets, TimeSpan grace, bool deadlineBeforeSignals)
{
    private sealed record Child(Process Process, IProcessTerminationTarget Owner);
    private readonly ConcurrentDictionary<int, Child> _children = new();
    private readonly ConcurrentDictionary<int, byte> _hard = new();
    private readonly ConcurrentDictionary<string, string> _errors = new();
    private readonly ConcurrentDictionary<int, List<ProcessSignalResult>> _signals = new();
    private readonly ManualResetEventSlim _signaled = new();
    private static readonly TimeSpan SignalBudget = TimeSpan.FromSeconds(1);

    public IReadOnlyList<ProcessTerminationResult> Run()
    {
        foreach (var target in targets) target.BeginTermination();
        CaptureAll();
        var killer = new Thread(KillAtDeadline) { IsBackground = true, Name = "Prozess-Abschalttermin" };
        killer.Start(); // Before any interruption can encounter a blocked pipe.
        try
        {
            InterruptWorkers();
            SendConsoleSignals();
            _signaled.Set();
            if (!killer.Join(grace + TimeSpan.FromSeconds(2)))
                foreach (var target in targets) _errors[target.Key] = "Zeitlimit des harten Prozess-Abschaltversuchs.";
            return Results();
        }
        finally
        {
            _signaled.Set();
            if (!killer.IsAlive)
            {
                foreach (var target in targets) target.EndTermination();
                foreach (var child in _children.Values) child.Process.Dispose();
                _signaled.Dispose();
            }
            // A late kill still owns its handles. It releases them when it eventually returns.
            else new Thread(() =>
            {
                killer.Join();
                foreach (var target in targets) target.EndTermination();
                foreach (var child in _children.Values) child.Process.Dispose();
                _signaled.Dispose();
                Trace.TraceWarning("Prozess-Abschaltversuch nach Zeitlimit nachträglich beendet.");
            }) { IsBackground = true, Name = "Späte Prozessbeendigung" }.Start();
        }
    }

    private void CaptureAll()
    {
        foreach (var target in targets)
        {
            try
            {
                foreach (var process in target.CaptureProcesses())
                    if (!_children.TryAdd(process.Id, new(process, target))) process.Dispose();
            }
            catch (Exception ex) { _errors[target.Key] = "Prozessbaum erfassen: " + ex.Message; }
        }
    }

    private void InterruptWorkers()
    {
        foreach (var target in targets)
            new Thread(() =>
            {
                try { target.Interrupt(); }
                catch (Exception ex) { Trace.TraceWarning("Unterbrechungsnachricht: " + ex.Message); }
            }) { IsBackground = true, Name = "Worker unterbrechen" }.Start();
    }

    private void SendConsoleSignals()
    {
        var watch = Stopwatch.StartNew();
        foreach (var group in _children.Values.GroupBy(child => child.Owner.SignalHost))
        {
            var requests = group.Select(SignalRequest).OfType<ConsoleSignalRequest>().ToArray();
            var remaining = SignalBudget > watch.Elapsed ? SignalBudget - watch.Elapsed : TimeSpan.Zero;
            foreach (var reply in ProcessSignalSender.Send(group.Key, requests, remaining))
            {
                var list = _signals.GetOrAdd(reply.ProcessId, _ => []);
                lock (list) list.Add(new(reply.Signal, reply.Sent, reply.Detail));
            }
        }
    }

    private ConsoleSignalRequest? SignalRequest(Child child)
    {
        try
        {
            if (Exited(child.Process)) return null;
            return new(child.Process.Id, child.Owner.GroupId, child.Process.StartTime.ToUniversalTime().Ticks);
        }
        catch (Exception ex)
        {
            _signals[child.Process.Id] = [new("Prozessidentität prüfen", false, ex.Message)];
            return null; // Exiting during signal preparation must not abort the other targets.
        }
    }

    private void KillAtDeadline()
    {
        if (!deadlineBeforeSignals) _signaled.Wait(SignalBudget);
        Thread.Sleep(grace);
        CaptureAll(); // Include descendants created during the grace period.
        foreach (var target in targets)
        {
            try
            {
                foreach (var child in _children.Values.Where(child => ReferenceEquals(child.Owner, target) && !Exited(child.Process)))
                    _hard[child.Process.Id] = 0;
                target.Stop();
            }
            catch (Exception ex) { _errors[target.Key] = "Hartes Beenden: " + ex.Message; }
        }
    }

    private IReadOnlyList<ProcessTerminationResult> Results()
    {
        var watch = Stopwatch.StartNew();
        var results = new List<ProcessTerminationResult>();
        foreach (var (pid, child) in _children.OrderBy(pair => pair.Key))
        {
            if (!Exited(child.Process)) child.Process.WaitForExit((int)Math.Max(0, 500 - watch.ElapsedMilliseconds));
            _errors.TryGetValue(child.Owner.Key, out var error);
            if (!Exited(child.Process)) error = "Zeitlimit: Prozessende nicht bestätigt. " + error;
            var signals = _signals.TryGetValue(pid, out var attempts) ? attempts.ToArray() : [];
            var status = Status(pid, signals, error);
            var name = child.Owner.Name + (pid == child.Owner.HostId ? " (Prozesshost)" : "");
            results.Add(new(child.Owner.Key, pid, name, status, signals, error));
        }
        foreach (var target in targets.Where(target => !_children.Values.Any(child => ReferenceEquals(child.Owner, target))))
            if (_errors.TryGetValue(target.Key, out var error)) results.Add(new(target.Key, target.HostId, target.Name, ProcessTerminationStatus.Error, [], error));
        return results;
    }

    private ProcessTerminationStatus Status(int pid, IReadOnlyList<ProcessSignalResult> signals, string? error)
    {
        if (error is not null) return ProcessTerminationStatus.Error;
        if (_hard.ContainsKey(pid)) return ProcessTerminationStatus.Killed;
        return signals.Any(signal => signal.Sent) ? ProcessTerminationStatus.ExitedOnSignal : ProcessTerminationStatus.AlreadyExited;
    }

    internal static bool Exited(Process process)
    {
        try { return process.HasExited; }
        catch (InvalidOperationException) { return true; }
    }
}
