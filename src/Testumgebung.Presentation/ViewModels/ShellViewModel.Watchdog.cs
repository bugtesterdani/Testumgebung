using Testumgebung.Engine;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    private SafetyWatchdog? _watchdog;
    private SafetyDiagnosis? _watchdogDiagnosis;
    private StationViewModel[] _watchdogStations = [];
    private string? _flightDiagnosisDirectory;

    /// <summary>Desktop starts exactly one monitor after constructing the application shell.</summary>
    public void StartSafetyWatchdog(string? diagnosisDirectory = null, IEscapeKeySource? escape = null)
    {
        if (_watchdog is not null) throw new InvalidOperationException("Watchdog läuft bereits.");
        _flightDiagnosisDirectory = diagnosisDirectory ?? Testumgebung.Persistence.Results.RunTraceFiles.DiagnosisDirectory;
        foreach (var station in Stations) station.FlightRecorderDirectory = _flightDiagnosisDirectory;
        var writer = new SafetyDiagnosisWriter(_flightDiagnosisDirectory, Emergency.LogSafetyError);
        Coordinator.EmergencyRuns.SafetyIncident += writer.ScheduleIncident;
        Volatile.Write(ref _watchdogStations, Stations.ToArray());
        Emergency.AfterShutdown = cause => WriteEmergencyDiagnosis(writer, cause);
        _watchdog = new SafetyWatchdog(_ui,
            () => Coordinator.EmergencyRuns.Snapshot().Where(run => run.IsExecuting).Select(SafetyRunSnapshot.FromRun).ToArray(),
            trip =>
            {
                try
                {
                    // Capture before the emergency fence detaches runs and clears their UI pumps.
                    var runs = Coordinator.EmergencyRuns.Snapshot().Where(run => run.IsExecuting).ToArray();
                    var entries = runs.Select(run => Diagnose(run, Volatile.Read(ref _watchdogStations))).ToArray();
                    Volatile.Write(ref _watchdogDiagnosis, new(trip.Cause, trip.ProbeWait,
                        typeof(ShellViewModel).Assembly.GetName().Version?.ToString() ?? "unbekannt", entries, Coordinator.Journal.Open));
                }
                catch (Exception ex) { Emergency.LogSafetyError(ex); }
                finally { Emergency.Trigger(trip.Cause); }
            }, rules: [new HardwareHeartbeatWatchdogRule(() => Volatile.Read(ref _hardwareHeartbeat)), new StepLimitWatchdogRule(), new OutputOnWatchdogRule(Coordinator.Pool.Outputs, notice =>
                _ui.PostBackground(() => Stations.FirstOrDefault(station => station.Name == notice.Station)?.ReportOutputWarning(notice)))], log: Emergency.LogSafetyError, escape: escape is null ? null : new EmergencyEscapeSource(escape, () => Emergency.IsActive), emergencyActive: () => Emergency.IsActive, monitorIdle: () => Coordinator.HardwareWatchdogEnabled);
        ConnectHardwareWatchdog();
        _watchdog.Start();
    }

    private void WriteEmergencyDiagnosis(SafetyDiagnosisWriter writer, Testumgebung.Contracts.EmergencyCause cause)
    {
        var diagnosis = Volatile.Read(ref _watchdogDiagnosis);
        if (diagnosis is not null && ReferenceEquals(diagnosis.Cause, cause))
            writer.Write(diagnosis with { FlightRecorderFiles = Emergency.FlightRecorderFiles });
        else if (Emergency.FlightRecorderFiles.Count > 0)
            writer.Write(new SafetyDiagnosis(cause, TimeSpan.Zero, typeof(ShellViewModel).Assembly.GetName().Version?.ToString() ?? "unbekannt",
                [], Coordinator.Journal.Open) { FlightRecorderFiles = Emergency.FlightRecorderFiles });
    }

    private static SafetyStationDiagnosis Diagnose(TestRun run, IReadOnlyList<StationViewModel> stations)
    {
        var stack = run.SafetyStack;
        return new(run.Options.StationName, run.RunId, run.Definition.Name, run.Definition.Version,
            stations.FirstOrDefault(station => station.Name == run.Options.StationName)?.SafetyEventBacklog ?? 0,
            stack, stack.LastOrDefault(frame => !frame.IsGroup));
    }

    public void StopSafetyWatchdog() { StopHardwareWatchdog(); _watchdog?.Dispose(); }
    /// <summary>Capture the selected run before WPF finishes routing ESC; never abort a replacement run or another selection.</summary>
    public Action? CaptureEscapeAbort() => !Emergency.IsActive && Page is ShellPage.Operator or ShellPage.Debug or ShellPage.Protocol
        && SelectedStation.IsRunning ? SelectedStation.CaptureRunAbort() : null;
    private sealed class EmergencyEscapeSource(IEscapeKeySource source, Func<bool> active) : IEscapeKeySource
    {
        public EscapeKeySnapshot Read()
        {
            var key = source.Read();
            return active() ? key with { Eligible = false, Foreground = false } : key;
        }
        public IReadOnlyList<EscapeKeySnapshot> ReadCompleted() => active()
            ? source.ReadCompleted().Select(key => key with { Eligible = false, Foreground = false }).ToArray()
            : source.ReadCompleted();
    }
}
