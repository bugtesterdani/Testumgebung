using Testumgebung.Contracts;
using Testumgebung.Engine;

namespace Testumgebung.Persistence.Stations;

public sealed partial class DevicePool
{
    private int _emergencyLocked;
    public bool EmergencyLocked => Volatile.Read(ref _emergencyLocked) != 0;
    internal void SetEmergencyLock(bool locked) => Volatile.Write(ref _emergencyLocked, locked ? 1 : 0);
}

public sealed partial class StationCoordinator
{
    private EmergencyCause? _emergencyCause;
    private long _emergencyGeneration;
    public long EmergencyGeneration => Volatile.Read(ref _emergencyGeneration);
    public EmergencyStopOptions EmergencySettings => Volatile.Read(ref _setup).Sicherheit.Notabschaltung;
    public IReadOnlyList<string> EmergencyDeviceNames => Volatile.Read(ref _setup).Devices.Select(device => device.Name).ToArray();
    public EmergencyRunRegistry EmergencyRuns { get; } = new();
    public Testumgebung.Workers.ProcessCatalog Processes => EmergencyRuns.Processes;
    public bool EmergencyBlocked => Volatile.Read(ref _emergencyCause) is not null;
    public event Action<string>? EmergencyAcknowledged;
    public void BeginEmergency(EmergencyCause cause)
    {
        Processes.Fence();
        Volatile.Write(ref _emergencyCause, cause);
        Interlocked.Increment(ref _emergencyGeneration);
        Pool.SetEmergencyLock(true);
    }

    public void AcknowledgeEmergency(EmergencyCause cause, string user, string reason)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Benutzer und Begründung zur Quittierung sind erforderlich.");
        if (!ReferenceEquals(Volatile.Read(ref _emergencyCause), cause)) return;
        EmergencyAcknowledged?.Invoke($"PC-weite Notabschaltung quittiert durch {user.Trim()}; Grund: {reason.Trim()}; Ursache: {cause}");
        lock (_gate) _running.Clear();
        EmergencyRuns.Acknowledge(cause);
        Processes.Acknowledge();
        Pool.SetEmergencyLock(false);
        Interlocked.CompareExchange(ref _emergencyCause, null, cause);
    }
}
