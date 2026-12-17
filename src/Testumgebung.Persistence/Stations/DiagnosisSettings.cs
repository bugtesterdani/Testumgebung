namespace Testumgebung.Persistence.Stations;

public sealed class DiagnosisSettings
{
    public RunTraceSettings Ablaufaufzeichnung { get; set; } = new();
}

public sealed class RunTraceSettings
{
    public int MaxDateiMB { get; set; } = 500;
    public int AufbewahrungTage { get; set; } = 14;
    public int MaxGesamtGB { get; set; } = 5;
}
