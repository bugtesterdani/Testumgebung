using Testumgebung.Contracts;

namespace Testumgebung.Presentation.ViewModels;

/// <summary>Display only: trailing time-window secant, with interpolation at the window boundary.
/// Never feeds the evaluator, result file or curve editor. No value is invented at the first sample.</summary>
public static class AuraGradient
{
    public static Waveform? Calculate(Waveform raw, double windowSeconds)
    {
        if (!double.IsFinite(windowSeconds) || windowSeconds <= 0 || raw.Count < 2) return null;
        if (!HasValidSamples(raw)) return null;
        var times = new double[raw.Count - 1];
        var slopes = new double[times.Length];
        var left = 0;
        for (var i = 1; i < raw.Count; i++)
        {
            var end = raw.TimeOf(i);
            var start = Math.Max(raw.TimeOf(0), end - windowSeconds);
            while (left + 1 < i && raw.TimeOf(left + 1) <= start) left++;
            var value = Interpolate(raw, left, start);
            var slope = (raw.Values[i] - value) / (end - start);
            if (!double.IsFinite(slope)) return null;
            times[i - 1] = end;
            slopes[i - 1] = slope;
        }
        return new(raw.Channel + " · Anzeige-Steigung", string.IsNullOrEmpty(raw.Unit) ? "1/s" : raw.Unit + "/s",
            0, raw.Start, slopes, times);
    }

    private static bool HasValidSamples(Waveform raw)
    {
        if (raw.TimeValues is { } timeValues && timeValues.Count != raw.Count) return false;
        for (var i = 0; i < raw.Count; i++)
        {
            var time = raw.TimeOf(i);
            if (!double.IsFinite(time) || !double.IsFinite(raw.Values[i])) return false;
            if (i > 0 && time <= raw.TimeOf(i - 1)) return false;
        }
        return true;
    }

    private static double Interpolate(Waveform raw, int left, double time)
    {
        var t0 = raw.TimeOf(left);
        if (time == t0) return raw.Values[left];
        var fraction = (time - t0) / (raw.TimeOf(left + 1) - t0);
        return raw.Values[left] * (1 - fraction) + raw.Values[left + 1] * fraction;
    }

    // Legacy result curves may contain synthetic limit knots. Only measured timestamps are eligible.
    internal static Waveform OriginalSamples(Waveform wave, EnvelopeTraceMetadata? metadata)
    {
        if (metadata is null) return wave;
        var original = metadata.OriginalTimes.ToHashSet();
        var indices = Enumerable.Range(0, wave.Count).Where(i => original.Contains(wave.TimeOf(i))).ToArray();
        return new(wave.Channel, wave.Unit, 0, wave.Start,
            indices.Select(i => wave.Values[i]).ToArray(), indices.Select(wave.TimeOf).ToArray());
    }
}
