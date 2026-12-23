/**
 * @file
 * @brief Zahlenkodierung für das interne JSON-Lines-Protokoll der Code-Worker.
 */
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Testumgebung.Workers;

/// <summary>Int64 bleibt eine JSON-Ganzzahl, Double behält auch bei ganzzahligem Wert seinen Typ.
/// Nichtendliche Double-Werte verwenden ein reserviertes Array aus Typkennung und Literal.
/// Normale Benutzerskalare sind keine Arrays; Geräte-Wörterbücher bleiben separate JSON-Objekte.</summary>
internal static class WireNumber
{
    internal const string NonFiniteTag = "$tu.nonfinite";

    internal static JsonNode Write(double number)
    {
        if (!double.IsFinite(number))
            return new JsonArray(NonFiniteTag, number.ToString(CultureInfo.InvariantCulture));
        var text = number.ToString("R", CultureInfo.InvariantCulture);
        return JsonNode.Parse(text.Contains('.') || text.Contains('E') || text.Contains('e') ? text : text + ".0")!;
    }

    internal static bool TryReadNonFinite(JsonNode node, out double number)
    {
        number = double.NaN;
        if (node is not JsonArray { Count: 2 } arr || arr[0] is not JsonValue tag || !tag.TryGetValue<string>(out var tagName)
            || tagName != NonFiniteTag || arr[1] is not JsonValue literal || !literal.TryGetValue<string>(out var text)) return false;
        switch (text)
        {
            case "NaN": return true;
            case "Infinity": number = double.PositiveInfinity; return true;
            case "-Infinity": number = double.NegativeInfinity; return true;
            default: return false;
        }
    }

    internal static double ReadDouble(JsonNode node)
        => TryReadNonFinite(node, out var nonfinite) ? nonfinite : node.GetValue<double>();

    internal static long ReadInt(JsonNode node)
    {
        if (node.GetValueKind() == JsonValueKind.String)
            return long.Parse((string)node!, CultureInfo.InvariantCulture);
        // Fractional numeric input is a legacy conversion; decimal avoids rounding Int64 through Double.
        return node.GetValueKind() == JsonValueKind.Number
            ? checked((long)node.GetValue<decimal>())
            : throw new InvalidOperationException("Ganzzahl erwartet.");
    }
}
