using System.Text.Json.Serialization;

namespace Testumgebung.Persistence.Stations;

[JsonConverter(typeof(JsonStringEnumConverter<ShutdownStepKind>))]
public enum ShutdownStepKind { GeraetSicher, Setzen, Pruefen, WartenBis, Warten }
[JsonConverter(typeof(JsonStringEnumConverter<ShutdownFailureAction>))]
public enum ShutdownFailureAction { Weiter, Notabschaltung }

public sealed class ShutdownStep
{
    public string Name { get; set; } = "";
    public ShutdownStepKind Art { get; set; }
    public int Gruppe { get; set; }
    public double Zeitbudget { get; set; } = 5;
    public ShutdownFailureAction BeiFehler { get; set; }
    public string Geraet { get; set; } = "";
    public string Ressource { get; set; } = "";
    public double Wert { get; set; }
    public string Bedingung { get; set; } = "<=";
    public double Toleranz { get; set; }
    public double Intervall { get; set; } = 0.1;
    public double Dauer { get; set; }
    [JsonIgnore] public string Description => string.IsNullOrWhiteSpace(Name) ? $"{Art} {Geraet}{Ressource}" : Name;
}

public sealed class ShutdownSequence
{
    public List<ShutdownStep> Schritte { get; set; } = [];
    public bool AbschliessendAlleGeraete { get; set; } = true;

    public void Validate(StationSetup setup, StationConfig station)
    {
        if (Schritte is null) Fail(station, "Schritte fehlen.");
        foreach (var step in Schritte!) ValidateStep(setup, station, step);
        var worst = Schritte.GroupBy(step => step.Gruppe).Sum(group => group.Max(step => step.Zeitbudget));
        if (AbschliessendAlleGeraete) worst += setup.Sicherheit.Notabschaltung.JeGeraet;
        var minimum = setup.Sicherheit.Notabschaltung.MinimumShutdownBudget(worst);
        if (setup.Sicherheit.Notabschaltung.Gesamtbudget < minimum)
            Fail(station, $"Zeitbudget {worst:0.###} s je Durchlauf benötigt zusätzlich Reserven für Vorbereitung und Prozessbeendigung. Gesamtbudget der Notabschaltung auf mindestens {minimum:0} s erhöhen.");
    }

    private static void ValidateStep(StationSetup setup, StationConfig station, ShutdownStep step)
    {
        if (step is null) { Fail(station, "Leerer Schritt."); return; }
        if (!Enum.IsDefined(step.Art) || !Enum.IsDefined(step.BeiFehler)) Fail(station, "Unbekannte Schrittart oder Fehleraktion.");
        ValidateNumbers(station, step);
        ValidateReference(setup, station, step);
        ValidateTiming(station, step);
        if (step.Art is ShutdownStepKind.Pruefen or ShutdownStepKind.WartenBis && step.Bedingung is not ("<" or "<=" or ">" or ">=" or "=")) Fail(station, "Bedingung muss <, <=, >, >= oder = sein.");
    }
    private static void ValidateNumbers(StationConfig station, ShutdownStep step)
    {
        if (!double.IsFinite(step.Zeitbudget) || step.Zeitbudget <= 0 || step.Zeitbudget > 3600) Fail(station, "Zeitbudget muss größer als 0 und höchstens 3600 Sekunden sein.");
        if (!double.IsFinite(step.Wert) || !double.IsFinite(step.Toleranz) || step.Toleranz < 0) Fail(station, "Wert/Toleranz ungültig.");
    }
    private static void ValidateReference(StationSetup setup, StationConfig station, ShutdownStep step)
    {
        if (step.Art == ShutdownStepKind.GeraetSicher && (setup.Device(step.Geraet) is null || !station.Resources.Any(resource => resource.Device == step.Geraet))) Fail(station, "Gerät muss dem Prüfplatz zugeordnet sein.");
        if (step.Art is ShutdownStepKind.Setzen or ShutdownStepKind.Pruefen or ShutdownStepKind.WartenBis && !station.Resources.Any(resource => resource.Name == step.Ressource)) Fail(station, "Ressource muss dem Prüfplatz zugeordnet sein.");
    }
    private static void ValidateTiming(StationConfig station, ShutdownStep step)
    {
        if (step.Art == ShutdownStepKind.WartenBis && (!double.IsFinite(step.Intervall) || step.Intervall <= 0 || step.Intervall > 3600)) Fail(station, "Leseintervall ungültig.");
        if (step.Art == ShutdownStepKind.Warten && (!double.IsFinite(step.Dauer) || step.Dauer < 0 || step.Dauer > step.Zeitbudget)) Fail(station, "Wartezeit muss innerhalb des Schrittbudgets liegen.");
    }

    private static void Fail(StationConfig station, string message) => throw new StationSetupException($"Abschaltsequenz {station.Name}: {message}");
}
