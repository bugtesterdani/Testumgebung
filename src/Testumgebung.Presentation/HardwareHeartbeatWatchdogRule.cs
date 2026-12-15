using Testumgebung.Contracts;

namespace Testumgebung.Presentation;

/// <summary>Detects a blocked native heartbeat access independently of the heartbeat thread.</summary>
public sealed class HardwareHeartbeatWatchdogRule(Func<HardwareHeartbeat?> heartbeat) : ISafetyWatchdogRule
{
    public bool MonitorWhenIdle => true;
    public EmergencyCause? Evaluate(IReadOnlyList<SafetyRunSnapshot> runs, DateTimeOffset now)
        => heartbeat()?.IsOverdue == true
            ? new(EmergencyTrigger.Watchdog, now, null, "Hardware-Watchdog: Herzschlag-Zeitlimit überschritten.")
            : null;
}
