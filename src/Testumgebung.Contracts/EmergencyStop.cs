namespace Testumgebung.Contracts;

public enum EmergencyTrigger { Watchdog, Escape, Manual, Test }

public sealed record EmergencyCause(EmergencyTrigger Trigger, DateTimeOffset Time, string? Station, string Message)
{
    public bool OperatorInitiated => Trigger is EmergencyTrigger.Escape or EmergencyTrigger.Manual;
    public override string ToString() => $"{Trigger}: {Message}" + (Station is null ? "" : $" ({Station})");
}

/// <summary>Access from a detached run must never be treated as an ordinary operator abort.</summary>
public sealed class EmergencyStopException(string message) : Exception(message);

public sealed record EmergencyStopOptions
{
    public const int PreparationBudgetSeconds = 1;
    public const int ProcessCleanupReserveSeconds = 3;
    public const double ShutdownRoundReserveSeconds = 0.1;
    public int OberflaecheOhneAntwort { get; init; } = 5;
    public int KarenzNachAbbruch { get; init; } = 3;
    public int AbbruchHoechstdauer { get; init; } = 30;
    public int Gesamtbudget { get; init; } = 15;
    public int JeGeraet { get; init; } = 5;
    public int GnadenfristProzesse { get; init; } = 2;

    /// <summary>Preparation (heartbeat/fencing share one budget, then cancellation and preemption),
    /// followed by two complete rounds. Process termination overlaps the first round.</summary>
    public double MinimumShutdownBudget(double sequenceSeconds)
    {
        var round = Math.Max(sequenceSeconds, JeGeraet) + ShutdownRoundReserveSeconds;
        return Math.Ceiling(3 * PreparationBudgetSeconds + Math.Max(round, GnadenfristProzesse + ProcessCleanupReserveSeconds) + round);
    }

    public void Validate()
    {
        foreach (var seconds in new[] { OberflaecheOhneAntwort, AbbruchHoechstdauer, Gesamtbudget, JeGeraet })
            if (seconds is < 1 or > 3600) throw new ArgumentException("Notabschaltung: Zeiten müssen zwischen 1 und 3600 Sekunden liegen.");
        foreach (var seconds in new[] { KarenzNachAbbruch, GnadenfristProzesse })
            if (seconds is < 0 or > 300) throw new ArgumentException("Notabschaltung: Karenz und Gnadenfrist müssen zwischen 0 und 300 Sekunden liegen.");
        if (KarenzNachAbbruch > AbbruchHoechstdauer) throw new ArgumentException("Notabschaltung: Karenz überschreitet die Abbruchhöchstdauer.");
        if (Gesamtbudget < 2 * JeGeraet + GnadenfristProzesse + 1)
            throw new ArgumentException("Notabschaltung: Gesamtbudget muss zwei Gerätebudgets, die Prozess-Gnadenfrist und eine Sekunde Reserve abdecken.");
    }
}
