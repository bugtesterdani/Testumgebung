using System.Diagnostics;
using System.Text.Json.Nodes;
using Testumgebung.Domain.Processes;

namespace Testumgebung.Workers;

public sealed partial class WorkerProcess
{
    private ProcessJob? _job;
    private string? _directory;
    private string _signalHost = "", _name = "Worker";
    private int _hostId, _targetId, _terminating, _terminationFinished, _disposeRequested;
    public bool EmergencyStopping => Volatile.Read(ref _terminating) != 0;
    internal bool TerminationFinished => Volatile.Read(ref _terminationFinished) != 0;
    private int ReadTargetId()
    {
        if (Volatile.Read(ref _targetId) != 0) return _targetId;
        if (_directory is not null)
        {
            try { if (int.TryParse(File.ReadAllText(Path.Combine(_directory, "target.pid")), out var target)) { _targetId = target; return target; } }
            catch (IOException) { }
        }
        return _hostId;
    }
    string IProcessTerminationTarget.Key => "worker-" + _hostId;
    string IProcessTerminationTarget.Name => _name;
    string IProcessTerminationTarget.SignalHost => _signalHost;
    int IProcessTerminationTarget.GroupId => ProcessId;
    int IProcessTerminationTarget.HostId => _hostId;
    IReadOnlyList<Process> IProcessTerminationTarget.CaptureProcesses()
    {
        var ids = _job?.ActiveProcessIds ?? (ProcessTerminationBatch.Exited(_process) ? [] : new[] { _hostId });
        var processes = new List<Process>();
        foreach (var pid in ids)
        {
            try { var process = Process.GetProcessById(pid); _ = process.Handle; processes.Add(process); }
            catch (ArgumentException) { }
        }
        return processes;
    }
    internal void PrepareEmergencyStop() => Volatile.Write(ref _terminating, 1);
    void IProcessTerminationTarget.BeginTermination() => PrepareEmergencyStop();
    void IProcessTerminationTarget.EndTermination()
    {
        Volatile.Write(ref _terminationFinished, 1);
        if (ProcessTerminationBatch.Exited(_process)) Dispose();
    }
    void IProcessTerminationTarget.Interrupt()
    {
        var active = _handlers.Keys.ToArray();
        foreach (var id in active) Send(new JsonObject { ["t"] = "cancel", ["id"] = id });
        // "exit" stops the worker main loop immediately, including active cleanup code.
        // Busy workers retain the full grace period after cancellation.
        if (active.Length == 0) Send(new JsonObject { ["t"] = "exit" });
    }
    void IProcessTerminationTarget.Stop() => EmergencyStop();
    public IReadOnlyList<ProcessTerminationResult> EmergencyStop(TimeSpan grace)
    {
        if (grace < TimeSpan.Zero || grace > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(grace));
        return new ProcessTerminationBatch([this], grace, true).Run();
    }
}
