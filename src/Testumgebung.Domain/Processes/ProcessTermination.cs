namespace Testumgebung.Domain.Processes;

public enum ProcessTerminationStatus { AlreadyExited, ExitedOnSignal, Killed, Error }

public sealed record ProcessSignalResult(string Signal, bool Sent, string? Detail = null);

public sealed record ProcessTerminationResult(string Handle, int ProcessId, string Name,
    ProcessTerminationStatus Status, IReadOnlyList<ProcessSignalResult> Signals, string? Error = null);
