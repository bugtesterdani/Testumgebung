using Testumgebung.Contracts;
using Testumgebung.Hardware;

namespace Testumgebung.Presentation;

/// <summary>Output limits apply during pauses, idle and shutdown as well as active tests.</summary>
public sealed class OutputOnWatchdogRule(OutputOnTracker tracker, Action<OutputOnSnapshot>? warning = null) : ISafetyWatchdogRule
{
    public bool MonitorWhenIdle => true;

    public EmergencyCause? Evaluate(IReadOnlyList<SafetyRunSnapshot> runs, DateTimeOffset now)
    {
        foreach (var channel in tracker.Channels)
        {
            if (channel.Snapshot() is { } active && active.Elapsed.TotalSeconds >= active.LimitSeconds)
                return new(EmergencyTrigger.Watchdog, now, active.Station,
                    $"{active.Resource} ({active.Station}) seit {active.Elapsed.TotalSeconds:0.###} s eingeschaltet, erlaubt {active.LimitSeconds:0.###} s.");
        }
        if (warning is not null)
            foreach (var channel in tracker.Channels)
                if (channel.TakeWarning() is { } notice) warning(notice);
        return null;
    }
}
