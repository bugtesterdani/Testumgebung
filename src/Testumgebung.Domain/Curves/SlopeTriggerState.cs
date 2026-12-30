namespace Testumgebung.Domain.Curves;

/// <summary>One-shot level/Schmitt trigger. No elapsed-time cutoff; a positive hysteresis requires arming from the opposite side first.</summary>
internal sealed class SlopeTriggerState(TraceChannelDefinition channel)
{
    private bool _armed = channel.SlopeStartHysteresis is null or 0;

    internal static void Validate(TraceChannelDefinition definition, bool isSlope)
    {
        if (definition.SlopeStartMinimum is not { } threshold)
        {
            if (definition.UsesExtendedTrigger)
                throw new ArgumentException("Triggeroptionen benötigen einen Startmesswert.");
            return;
        }

        if (!isSlope || !double.IsFinite(threshold))
            throw new ArgumentException("Startmesswerte sind nur bei Steigungsauswertung zulässig und müssen endlich sein.");
        var hysteresis = definition.SlopeStartHysteresis ?? 0;
        var arm = threshold + (definition.SlopeStartFalling ? hysteresis : -hysteresis);
        if (!double.IsFinite(hysteresis) || hysteresis < 0 || !double.IsFinite(arm))
            throw new ArgumentException("Triggerhysterese muss endlich und nichtnegativ sein.");
    }

    public bool Observe(double value)
    {
        if (channel.SlopeStartMinimum is not { } threshold) return true;
        var hysteresis = channel.SlopeStartHysteresis ?? 0;
        if (!_armed)
        {
            _armed = channel.SlopeStartFalling ? value >= threshold + hysteresis : value <= threshold - hysteresis;
            return false;
        }
        return channel.SlopeStartFalling ? value <= threshold : value >= threshold;
    }
}
