namespace Testumgebung.Persistence.Stations;

public sealed class DiagnosisSettings
{
    public RunTraceSettings Ablaufaufzeichnung { get; set; } = new();
    public FlightRecorderSettings Flugschreiber { get; set; } = new();
}

public sealed class RunTraceSettings
{
    public int MaxDateiMB { get; set; } = 500;
    public int AufbewahrungTage { get; set; } = 14;
    public int MaxGesamtGB { get; set; } = 5;
}

public sealed class FlightRecorderSettings
{
    public int Eintraege { get; set; } = 20_000;
}
