using Testumgebung.Contracts;

namespace Testumgebung.Presentation;

/// <summary>Escalate only a step whose own time-limit cancellation did not make it return.</summary>
public sealed class StepLimitWatchdogRule : ISafetyWatchdogRule
{
    public EmergencyCause? Evaluate(IReadOnlyList<SafetyRunSnapshot> runs, DateTimeOffset now)
    {
        foreach (var run in runs)
            foreach (var step in run.StepLimits)
                if (step.SinceCancellation is { } since && since >= TimeSpan.FromSeconds(run.Options.KarenzNachAbbruch))
                    return new(EmergencyTrigger.Watchdog, now, run.Station,
                        $"Schritt {step.Name} ({run.Station}) reagiert nicht auf sein Zeitlimit.");
        return null;
    }
}
