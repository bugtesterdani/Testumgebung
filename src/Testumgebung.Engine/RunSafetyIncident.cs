using Testumgebung.Hardware;

namespace Testumgebung.Engine;

/// <summary>A lock-free snapshot captured at a detected limit, before the step can unwind.</summary>
public sealed record RunSafetyIncident(string Kind, DateTimeOffset Time, string Message, string NodeId,
    string RunId, string Station, string Program, string Version, IReadOnlyList<ExecutionFrame> Stack,
    IReadOnlyList<HardwareAccess> OpenAccesses)
{
    public string? FlightRecorderFile { get; init; }
}

public sealed partial class TestRun
{
    internal RunSafetyIncident CaptureSafetyIncident(string kind, string nodeId, string message)
        => new(kind, Clock.Now, message, nodeId, RunId, Options.StationName, Definition.Name,
            Definition.Version, SafetyStack, Options.AccessJournal?.Open ?? []);

    internal void PublishSafetyIncident(RunSafetyIncident incident)
    {
        if (!IsEmergencyStopped && CaptureFlightRecorder(incident.Kind, incident) is { } path)
            incident = incident with { FlightRecorderFile = path };
        Options.EmergencyRegistry?.ReportSafetyIncident(incident);
    }

    internal void ReportSafetyIncident(string kind, string nodeId, string message)
    {
        if (Options.EmergencyRegistry is not null || Options.FlightRecorder is not null) PublishSafetyIncident(CaptureSafetyIncident(kind, nodeId, message));
    }
}