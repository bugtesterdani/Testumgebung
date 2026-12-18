using System.Reflection;
using Testumgebung.Contracts;
using Testumgebung.Engine;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;

namespace Testumgebung.Presentation.ViewModels;

public sealed record TraceStartedInfo(string User, string Path);

public sealed partial class StationViewModel
{
    private readonly Func<bool> _canRecordTrace;
    private string? _recordRequestedBy, _activeTraceFile, _lastTraceFile;
    private TracePlan? _tracePlan;

    public event Action<TraceStartedInfo>? TraceStarted;
    internal event Action? FlightRecorderCompleted;
    public string TraceDirectory { get; set; } = RunTraceFiles.DefaultDirectory;
    public string FlightRecorderDirectory { get; set; } = RunTraceFiles.DiagnosisDirectory;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Directory, string Station), FlightRecorderRateLimit> FlightRates = new();

    private FlightRecorder? PrepareFlightRecorder(TracePlan? fullTrace, TestProject project, string runId, IReadOnlyDictionary<string, object?>? presets)
    {
        if (fullTrace is not null) return null;
        var setup = _coordinator?.Setup ?? new StationSetup();
        var capacity = Math.Clamp(setup.Diagnose?.Flugschreiber?.Eintraege ?? 20_000, 0, 1_000_000);
        if (capacity == 0) return null;
        var order = presets?.GetValueOrDefault("Auftrag") as string;
        var header = CreateTraceHeader(project, runId, _startupUser(), DateTimeOffset.Now, order);
        var rate = FlightRates.GetOrAdd((FlightRecorderDirectory, Name), _ => new());
        return new(capacity, rate, setup, FlightRecorderDirectory, runId, header,
            error => _ui.Post(() => AddProtocol(new ProtocolEntry(_clock.Now, ProtocolKind.Info, "Flugschreiber", "—", "", "", null, error.Message))),
            completed: () => _ui.Post(() => FlightRecorderCompleted?.Invoke()));
    }
    public bool CanRecordTrace => _canRecordTrace();
    public bool CanArmTrace => CanRecordTrace && !IsRunning && !IsRecording;
    public bool RecordNextRun
    {
        get => CanRecordTrace && _recordRequestedBy is not null && _recordRequestedBy == _startupUser();
        set
        {
            if (value && !CanArmTrace) return;
            _recordRequestedBy = value ? _startupUser() : null;
            OnPropertyChanged(nameof(RecordNextRun));
        }
    }

    public bool IsRecording => ActiveTraceFile is not null;
    public string? ActiveTraceFile => _activeTraceFile;
    public string? LastTraceFile => _lastTraceFile;
    public string TraceToggleText => IsRecording ? "wird aufgezeichnet" : "Nächsten Lauf aufzeichnen";
    public bool CanOpenLastTrace => CanRecordTrace && !IsRunning && LastTraceFile is not null;

    internal void RefreshTraceRights()
    {
        if (!CanRecordTrace || (_recordRequestedBy is not null && _recordRequestedBy != _startupUser()))
            RecordNextRun = false;
        RaiseTraceState();
    }

    private void RaiseTraceState() => OnPropertiesChanged(nameof(CanRecordTrace), nameof(CanArmTrace), nameof(RecordNextRun),
        nameof(IsRecording), nameof(ActiveTraceFile), nameof(LastTraceFile), nameof(TraceToggleText), nameof(CanOpenLastTrace));

    private sealed class TracePlan(string path, string user, object header) : IRunTraceSink
    {
        public string Path { get; } = path;
        public string User { get; } = user;
        public object Header { get; } = header;
        public RunTraceRecorder? Recorder { get; set; }
        private string? _error;
        public string? Error { get => Volatile.Read(ref _error); set => Volatile.Write(ref _error, value); }
        public void Record(RunTraceEntry entry) => Recorder?.Record(entry);
    }

    private TracePlan? PrepareTrace(TestProject project, string runId, IReadOnlyDictionary<string, object?>? presets)
    {
        if (!RecordNextRun || _recordRequestedBy is not { } user) return null;
        var started = DateTimeOffset.Now;
        var order = presets?.GetValueOrDefault("Auftrag") as string;
        var program = TraceProgramName(project.Definition.Name, order);
        var path = Path.Combine(TraceDirectory, RunTraceFiles.FileName(Name, program, runId, started));
        return new TracePlan(path, user, CreateTraceHeader(project, runId, user, started, order));
    }

    private string TraceProgramName(string program, string? order)
        => PairContext is not null && !string.IsNullOrWhiteSpace(order) ? program + "_" + order : program;

    private object CreateTraceHeader(TestProject project, string runId, string user, DateTimeOffset started, string? order)
        => new { AppVersion = typeof(StationViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, Machine = Environment.MachineName,
            Station = Name, Program = project.Definition.Name, Version = project.Definition.Version, ReleaseId = ActiveRelease?.ReleaseId,
            Hash = ActiveRelease?.PackageSha256, RunId = runId, User = user, Start = started, Order = order };

    private void StartTrace(TracePlan? plan, TestRun run)
    {
        _tracePlan = null;
        if (plan is null || run.IsEmergencyStopped || EmergencyBlocked) return;
        _tracePlan = plan;
        RecordNextRun = false;
        _activeTraceFile = plan.Path;
        _lastTraceFile = null;
        RaiseTraceState();
        try
        {
            plan.Recorder = RunTraceFiles.CreateAtPath(_coordinator?.Setup ?? new StationSetup(), plan.Path, plan.Header,
                afterClose: () => _ui.Post(() => TraceClosed(plan)), error: message => plan.Error = message);
            plan.Recorder.Attach(run);
            TraceStarted?.Invoke(new(plan.User, plan.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            plan.Error = ex.Message;
            plan.Recorder?.Complete(null);
            run.ReportTraceFailure("Ablaufaufzeichnung abgebrochen: " + ex.Message);
            TraceClosed(plan);
        }
    }

    private void TraceClosed(TracePlan plan)
    {
        if (!string.Equals(_activeTraceFile, plan.Path, StringComparison.OrdinalIgnoreCase)) return;
        _activeTraceFile = null;
        if (plan.Error is null && File.Exists(plan.Path)) _lastTraceFile = plan.Path;
        RaiseTraceState();
    }

    private void FinishTrace(TracePlan? plan, Task<RunStatus> runTask, TestRun run)
    {
        if (plan?.Recorder is not { } recorder) return;
        var result = runTask.IsCompletedSuccessfully ? runTask.Result : (RunStatus?)null;
        if (run.IsEmergencyStopped && _emergency?.Completion is { } shutdown)
        {
            _ = FinishAfterEmergencyAsync(recorder, shutdown, result);
            return;
        }
        recorder.Complete(result);
    }

    private static async Task FinishAfterEmergencyAsync(RunTraceRecorder recorder, Task shutdown, RunStatus? result)
    {
        try { await shutdown.ConfigureAwait(false); }
        catch (Exception) { /* Notabschaltung bleibt unabhängig von der Diagnose. */ }
        finally { recorder.Complete(result); }
    }
}
