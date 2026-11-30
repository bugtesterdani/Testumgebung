using System.Text.Json.Serialization;

namespace Testumgebung.Domain.Definitions;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LoopWatchdogReaction { ERROR, Warnung }

/// <summary>Rechnerweite Sicherheitsvorgabe; laufende Prüfungen behalten ihren Startwert.</summary>
public sealed record LoopWatchdogOptions(bool Aktiv = true, int Runden = 1000, LoopWatchdogReaction Reaktion = LoopWatchdogReaction.ERROR)
{
    public static bool ValidRounds(int value) => value is >= 10 and <= 1000000;
    public static bool ValidOverride(int? value) => value is null or 0 || ValidRounds(value.Value);
    public void Validate()
    {
        if (!ValidRounds(Runden) || !Enum.IsDefined(Reaktion))
            throw new ArgumentException("Schleifenwächter: 10 bis 1.000.000 Runden und Reaktion ERROR oder Warnung erforderlich.");
    }
}
