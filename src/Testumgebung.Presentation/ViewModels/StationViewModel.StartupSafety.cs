using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class StationViewModel
{
    private readonly Func<string> _startupUser;
    private bool _startupChecking;
    private IReadOnlyList<string> _startupProblems = [];
    private int _incompleteBeforeStartup;
    private string _startupReason = "";
    private bool _applicationClosing;
    public bool StartupSafetyVisible => _startupChecking || _startupProblems.Count > 0;
    public bool StartupBlocked => _applicationClosing || StartupSafetyVisible || EmergencyBlocked;
    public void BlockForApplicationShutdown() { _applicationClosing = true; RaiseRunState(); }
    public bool CanAcknowledgeStartup => !_startupChecking && _startupProblems.Count > 0 && !string.IsNullOrWhiteSpace(StartupReason);
    public string StartupReason
    {
        get => _startupReason;
        set { if (SetProperty(ref _startupReason, value)) { OnPropertyChanged(nameof(CanAcknowledgeStartup)); AcknowledgeStartupCommand.RaiseCanExecuteChanged(); } }
    }
    public string? StartupSafetyText => _startupChecking ? "Sicherer Zustand beim Programmstart wird geprüft …"
        : _startupProblems.Count == 0 ? null : "Start gesperrt: " + string.Join(" ", _startupProblems) +
            (_incompleteBeforeStartup > 0 ? $" {_incompleteBeforeStartup} unvollständige Läufe: möglicher vorheriger Abbruch oder Absturz." : "") +
            " Geräte prüfen und Abweichung mit Begründung quittieren.";
    public string? StartupSafetyStatus => _coordinator?.ShutdownProblems(Name).Count > 0 ? "Abschaltzustand nicht bestätigt." :
        _coordinator?.ShutdownWasAcknowledged(Name) == true ? "Abschaltabweichung quittiert; keine Abschaltbestätigung." :
        _coordinator?.StartupChecked != true ? null :
        (_coordinator.StartupWasAcknowledged(Name) ? "Startabweichung quittiert; keine Abschaltbestätigung." :
            _startupProblems.Count == 0 ? "Startabschaltung bestätigt." : "Startabschaltung nicht bestätigt.") +
        (_incompleteBeforeStartup > 0 ? $" {_incompleteBeforeStartup} unvollständige Läufe aus einer vorherigen Sitzung." : "");
    public RelayCommand AcknowledgeStartupCommand { get; }

    public void RefreshStartupSafety(int incompleteRuns = 0)
    {
        _startupChecking = _coordinator?.StartupPending ?? false;
        _startupProblems = _coordinator?.StartupProblems(Name) ?? [];
        _incompleteBeforeStartup = incompleteRuns;
        foreach (var problem in _startupProblems)
            AddProtocol(new(DateTimeOffset.Now, ProtocolKind.Error, "Startabschaltung", "—", "", "", ResultRating.Error, problem));
        OnPropertiesChanged(nameof(StartupBlocked), nameof(StartupSafetyVisible), nameof(StartupSafetyText), nameof(StartupSafetyStatus), nameof(CanAcknowledgeStartup));
        AcknowledgeStartupCommand.RaiseCanExecuteChanged();
        RaiseRunState();
    }

    private void AcknowledgeStartup()
    {
        if (!CanAcknowledgeStartup || _coordinator is null) return;
        var user = _startupUser();
        var shutdown = _coordinator.ShutdownProblems(Name).Count > 0;
        if (string.IsNullOrWhiteSpace(user) || user == "Werker") user = Environment.UserName;
        if (!_coordinator.AcknowledgeStartup(Name, user, StartupReason)) return;
        AddProtocol(new(DateTimeOffset.Now, ProtocolKind.Info, "Startquittierung", "—", "", "", null,
            $"{user}: {StartupReason.Trim()}"));
        StartupReason = "";
        RefreshStartupSafety(_incompleteBeforeStartup);
        if (shutdown)
        {
            StatusText = "Bereit";
            Hint = "Abschaltabweichung mit Begründung quittiert. Neuer Start möglich, sofern kein Geräteaufruf mehr aussteht.";
        }
    }
}
