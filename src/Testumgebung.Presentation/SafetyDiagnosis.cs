using System.Text.Json;
using System.Text.Json.Serialization;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Hardware;

namespace Testumgebung.Presentation;

public sealed record SafetyStationDiagnosis(string Station, string RunId, string Program, string ProgramVersion,
    int EventBacklog, IReadOnlyList<ExecutionFrame> Stack, ExecutionFrame? CurrentStep);
public sealed record SafetyDiagnosis(EmergencyCause Cause, TimeSpan ProbeWait, string ApplicationVersion,
    IReadOnlyList<SafetyStationDiagnosis> Stations, IReadOnlyList<HardwareAccess> OpenAccesses)
{
    public IReadOnlyDictionary<string, string> FlightRecorderFiles { get; init; } = new Dictionary<string, string>();
}

/// <summary>Called after device shutdown. A slow or broken destination cannot hold the emergency thread indefinitely.</summary>
public sealed class SafetyDiagnosisWriter(string directory, Action<Exception> log,
    Action<string, string>? write = null, TimeSpan? budget = null)
{
    public void Write(SafetyDiagnosis diagnosis)
        => WriteBounded("notabschaltung", diagnosis.Cause.Time, diagnosis);

    public void ScheduleIncident(RunSafetyIncident incident)
    {
        // The run must neither wait for disk I/O nor for a blocked diagnostic writer.
        var supervisor = new Thread(() =>
        {
            try
            {
                WriteBounded(incident.Kind, incident.Time, new
                {
                    ApplicationVersion = typeof(SafetyDiagnosisWriter).Assembly.GetName().Version?.ToString() ?? "unbekannt",
                    Incident = incident
                });
            }
            catch (Exception ex) { TryLog(ex); }
        }) { IsBackground = true, Name = "Sicherheitsdiagnose-Auftrag" };
        try { supervisor.Start(); }
        catch (Exception ex) { TryLog(ex); }
    }

    private void WriteBounded<T>(string kind, DateTimeOffset time, T diagnosis)
    {
        var worker = new Thread(() =>
        {
            try
            {
                var name = $"{kind}-{time:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.json";
                var path = Path.Combine(directory, name);
                var json = JsonSerializer.Serialize(diagnosis, new JsonSerializerOptions
                    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });
                if (write is not null) write(path, json);
                else { Directory.CreateDirectory(directory); File.WriteAllText(path, json); }
            }
            catch (Exception ex) { TryLog(ex); }
        }) { IsBackground = true, Name = "Sicherheitsdiagnose" };
        worker.Start();
        if (!worker.Join(budget ?? TimeSpan.FromSeconds(1)))
            TryLog(new TimeoutException($"Zeitlimit beim Schreiben der {kind}-Diagnose."));
    }

    private void TryLog(Exception error)
    {
        try { log(error); }
        catch (Exception) { /* A logging failure must never crash the emergency worker. */ }
    }
}
