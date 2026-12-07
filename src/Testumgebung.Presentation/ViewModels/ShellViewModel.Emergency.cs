using Testumgebung.Contracts;
using Testumgebung.Presentation.Mvvm;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class ShellViewModel
{
    public EmergencyStop Emergency { get; private set; } = null!;
    private bool _developmentMode;
    public bool DevelopmentMode
    {
        get => _developmentMode;
        set { if (SetProperty(ref _developmentMode, value)) RaiseEmergencyAvailability(); }
    }
    public bool CanTriggerEmergency => DevelopmentMode || Stations.Any(station => station.IsSimulation) || Coordinator.Setup.Devices.All(device => device.IsSimulation);
    private RelayCommand? _triggerEmergency;
    public RelayCommand TriggerEmergencyCommand => _triggerEmergency ??= new(() => Emergency.Trigger(
        new(EmergencyTrigger.Manual, DateTimeOffset.UtcNow, SelectedStation.Name, "Manuell im Entwicklungs-/Simulationsmodus ausgelöst.")),
        () => CanTriggerEmergency && !Emergency.IsActive);

    private EmergencyStop CreateEmergencyStop(Action<Exception>? log)
    {
        var emergency = new EmergencyStop(Coordinator, grace => _codeRuntime?.EmergencyStop(grace) ?? [], log ?? TraceEmergency,
            () => _codeRuntime?.PrepareEmergencyStop(), () => _codeRuntime?.AcknowledgeEmergencyStop());
        Coordinator.ShutdownEmergencyRequested += cause => emergency.Trigger(cause);
        Coordinator.EmergencyAcknowledged += text => Audit(Session.User?.Upn ?? Environment.UserName, "Notabschaltung quittiert", text);
        Coordinator.SetupChanged += () => _ui.PostBackground(RaiseEmergencyAvailability);
        foreach (var station in Stations) station.AttachEmergency(emergency);
        emergency.Changed += () => _ui.PostBackground(() => TriggerEmergencyCommand.RaiseCanExecuteChanged());
        return emergency;
    }
    private static void TraceEmergency(Exception error) => System.Diagnostics.Trace.TraceError(error.ToString());
    private void RaiseEmergencyAvailability()
    {
        OnPropertyChanged(nameof(CanTriggerEmergency));
        TriggerEmergencyCommand.RaiseCanExecuteChanged();
    }
}
