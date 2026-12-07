using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationViewModel
{
    internal int SafetyEventBacklog => (_eventPump?.Backlog ?? 0) + Debug.SafetyEventBacklog;
    internal Action CaptureRunAbort()
    {
        var completion = _completion;
        return () => { if (ReferenceEquals(completion, _completion) && IsRunning) RequestAbort(); };
    }
    private Task DrainEmergencyStorageAsync()
    {
        var options = _emergency?.Result?.Options ?? _run?.Options.EmergencyStop ?? _coordinator?.EmergencySettings ?? new EmergencyStopOptions();
        return FinishEmergencyStorageAsync().WaitAsync(TimeSpan.FromSeconds(options.Gesamtbudget));
    }

    private async Task FinishEmergencyStorageAsync()
    {
        if (_emergency?.Completion is { } shutdown) await shutdown.ConfigureAwait(false);
        FlushShutdownResult();
        await DrainStorageAsync().ConfigureAwait(false);
    }

    private EmergencyStop? _emergency;
    private string _emergencyReason = "";
    private RelayCommand? _acknowledgeEmergency;
    private EmergencyCause? _displayedEmergency;
    public bool EmergencyBlocked => _emergency?.IsActive == true || _coordinator?.EmergencyBlocked == true;
    public bool CanAcknowledgeEmergency => _emergency is { IsActive: true, Result: not null } && !string.IsNullOrWhiteSpace(EmergencyReason);
    public string? EmergencyText => _emergency?.Cause is not { } cause ? null :
        "PC-weite Notabschaltung: " + cause + ". Alle Prüfplätze sind gesperrt. " +
        (_emergency.Result is not { } result ? "Abschaltung wird ausgeführt …" :
            result.Problems.Count == 0 ? "Abschaltversuche abgeschlossen. Anlage prüfen und mit Begründung PC-weit quittieren." :
            "Nicht bestätigt: " + string.Join(" ", result.Problems) + " Anlage prüfen und Abweichung mit Begründung PC-weit quittieren.");
    public string EmergencyReason
    {
        get => _emergencyReason;
        set
        {
            if (!SetProperty(ref _emergencyReason, value)) return;
            OnPropertyChanged(nameof(CanAcknowledgeEmergency));
            AcknowledgeEmergencyCommand.RaiseCanExecuteChanged();
        }
    }
    public RelayCommand AcknowledgeEmergencyCommand => _acknowledgeEmergency ??= new(() =>
    {
        var user = _startupUser();
        if (string.IsNullOrWhiteSpace(user) || user == "Werker") user = Environment.UserName;
        if (_emergency?.Acknowledge(user, EmergencyReason) == true) EmergencyReason = "";
    }, () => CanAcknowledgeEmergency);

    internal void AttachEmergency(EmergencyStop emergency)
    {
        _emergency = emergency;
        emergency.Changed += () =>
        {
            if (emergency.Result is not null) FlushShutdownResult();
            if (EmergencyBlocked) _completion?.TrySetResult();
            _ui.PostBackground(RefreshEmergency);
        };
    }

    private void RefreshEmergency()
    {
        if (_emergency?.Cause is { } cause)
        {
            if (!ReferenceEquals(_displayedEmergency, cause))
            {
                _displayedEmergency = cause;
                EmergencyReason = "";
                _eventPump?.Dispose();
                _eventPump = null;
            }
            LastStatus = new(ResultRating.Error, cause.OperatorInitiated);
            State = EngineState.Completed;
            StatusText = "Notabschaltung";
            Hint = "Alle Prüfplätze bis zur begründeten Quittierung gesperrt.";
            Selection.End("PC-weite Notabschaltung");
            foreach (var content in Contents) content.Cancel();
            Contents.Clear(); _contentById.Clear();
            OnPropertyChanged(nameof(ActiveContent));
            AddProtocol(new(cause.Time, ProtocolKind.Error, "Notabschaltung", "—", "", "", ResultRating.Error, EmergencyText ?? ""));
        }
        else if (_emergency?.Result is not null)
        {
            _displayedEmergency = null;
            EmergencyReason = "";
            StatusText = "Bereit";
            StatusKind = StationStatusKind.Idle;
            Hint = "Notabschaltung PC-weit quittiert. Neuer Start möglich, sofern kein Geräteaufruf mehr aussteht.";
        }
        OnPropertiesChanged(nameof(EmergencyBlocked), nameof(EmergencyText), nameof(CanAcknowledgeEmergency), nameof(StartupBlocked));
        AcknowledgeEmergencyCommand.RaiseCanExecuteChanged();
        RaiseRunState();
    }
}
