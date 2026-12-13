using System.Globalization;

namespace Testumgebung.Domain.Definitions;

/// <summary>Rechnerweite Vorgabe; ein expliziter Schrittwert (auch 0) hat Vorrang.</summary>
public sealed record StepLimitOptions(double Standard = 0)
{
    public const string Parameter = "MaximaleDauer";
    public static bool Valid(double seconds) => double.IsFinite(seconds) && seconds >= 0 && seconds <= int.MaxValue;
    public void Validate()
    {
        if (!Valid(Standard)) throw new ArgumentException("Schrittlimit: Sekunden müssen zwischen 0 und 2147483647 liegen.");
    }

    public static bool TryParse(string? text, out double seconds)
        => (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) ||
            double.TryParse(text, NumberStyles.Float, CultureInfo.GetCultureInfo("de-DE"), out seconds)) && Valid(seconds);

    public double Resolve(StepDefinition step)
    {
        var text = step.Parameters.GetValueOrDefault(Parameter);
        if (string.IsNullOrWhiteSpace(text)) return Standard;
        if (!TryParse(text, out var seconds)) throw new ArgumentException("Maximale Dauer: ungültige Sekundenangabe.");
        return seconds;
    }
}
