using System.Text.Json;
using Testumgebung.Contracts;

namespace Testumgebung.Domain.Curves;

public sealed record FrozenTraceCurve(string Key, string Hash, double[] Times, double[] Lower, double[] Upper)
{
    internal CurveDefinition ToCurve(string unit)
    {
        var separator = Key.LastIndexOf('@');
        return new() { Id = separator < 0 ? Key : Key[..separator], Name = Key, Version = separator < 0 ? "1" : Key[(separator + 1)..],
            Times = Times, Channels = [new("Untergrenze", unit, Lower), new("Obergrenze", unit, Upper)] };
    }
}

public sealed record TraceReplayChannel(string Name, string Unit, FrozenTraceCurve? Limits, FrozenTraceCurve? AbortLimits,
    double? SafetyMinimum, double? SafetyMaximum)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? SlopeStartMinimum { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SlopeStartFalling { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? SlopeStartHysteresis { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharedSlopeTrigger { get; init; }
}

/// <summary>Frozen configuration and authoritative assessment, never copies of the sample time axis.</summary>
public sealed record TraceRecordingSnapshot(int AlgorithmVersion, TraceReplayChannel[] Channels,
    SlopeLimits? Slope, string? LowerFormula, string? UpperFormula, double? Duration, bool TouchAllowed,
    int MaxPoints, double MaxGap, int MinimumPoints, double MinimumDuration, TraceTargetBand? Target,
    double? StopPercent, double? StopAbsolute, int AssessedRawPoints, bool Stopped, bool Complete,
    EnvelopeTraceMetadata[] Assessments)
{
    public const int CurrentAlgorithmVersion = 1;
    public const int TriggerAlgorithmVersion = 2;
    public const int ExtendedTriggerAlgorithmVersion = 3;
    public const int IndependentTimeAlgorithmVersion = 4;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndependentTimes { get; init; }
    public bool InvalidData { get; init; }

    public static TraceRecordingSnapshot Parse(string json)
    {
        var snapshot = JsonSerializer.Deserialize<TraceRecordingSnapshot>(json) ?? throw new FormatException("Aufnahme-Momentaufnahme fehlt.");
        if (snapshot.Channels is null || snapshot.Channels.Length is < 1 or > 8 || snapshot.Assessments is null
            || snapshot.AssessedRawPoints is < 0 or > 100000 || snapshot.MaxPoints is < 2 or > 100000)
            throw new FormatException("Ungültige Aufnahme-Momentaufnahme.");
        return snapshot;
    }

    public WaveformSet Reconstruct(IReadOnlyList<Waveform> raw)
    {
        ValidateRaw(raw);
        var definitions = Channels.Select(channel => new TraceChannelDefinition(channel.Name, channel.Unit, channel.Limits?.ToCurve(channel.Unit)) { AbortLimits = channel.AbortLimits?.ToCurve(channel.Unit), SlopeStartMinimum = channel.SlopeStartMinimum, SlopeStartFalling = channel.SlopeStartFalling,
            SlopeStartHysteresis = channel.SlopeStartHysteresis, SharedSlopeTrigger = channel.SharedSlopeTrigger }).ToArray();
        // Disable stopping rules for display replay: saved violations and the saved rating remain authoritative.
        var replay = new EnvelopeRecording(definitions, raw[0].Start, raw[0].Start, MaxPoints, MaxGap, MinimumDuration, TouchAllowed, null,
            Duration, Slope, LowerFormula is null ? null : new FormulaLimits(LowerFormula, UpperFormula!), null, MinimumPoints, Target, false, IndependentTimes);
        for (var index = 0; index < AssessedRawPoints; index++)
            replay.Add(raw[0].TimeOf(index), raw.Select(channel => channel.Values[index]).ToArray(), raw[0].Start,
                IndependentTimes ? raw.Select(channel => channel.TimeOf(index)).ToArray() : null);
        if (InvalidData) replay.Invalidate();
        var (baseline, calculated, hasSavedPartial) = EvaluateReplay(replay);
        var comparison = hasSavedPartial ? calculated : baseline;
        var newPartialViolation = !hasSavedPartial && calculated.Violations > baseline.Violations;
        var changed = AlgorithmVersion != (IndependentTimes ? IndependentTimeAlgorithmVersion : definitions.Any(channel => channel.UsesExtendedTrigger) ? ExtendedTriggerAlgorithmVersion
            : Channels.Any(channel => channel.SlopeStartMinimum is not null) ? TriggerAlgorithmVersion : CurrentAlgorithmVersion) || AssessmentChanged(comparison.Channels) || newPartialViolation;
        var waves = calculated.Data.Channels.Select(wave =>
        {
            var metadata = EnvelopeTraceMetadata.Decode(wave.Quality);
            var saved = Assessments.FirstOrDefault(assessment => assessment.Channel == wave.Channel);
            return metadata is not null && saved is not null
                ? wave with { Quality = (saved with { OriginalTimes = metadata.OriginalTimes, PartialWindowTimes = metadata.PartialWindowTimes }).Encode() } : wave;
        }).ToList();
        RestoreSavedChannels(waves, raw);
        ApplyReplayWarning(waves, changed);
        return AddMeasurements(waves, raw);
    }

    private (TraceEvaluation Baseline, TraceEvaluation Current, bool SavedPartial) EvaluateReplay(EnvelopeRecording replay)
    {
        var savedPartial = Assessments.Any(assessment => assessment.PartialWindowTimes.Count > 0);
        var stop = Assessments.Select(assessment => assessment.EarlyStop).FirstOrDefault(value => value is { HardLimit: false });
        if (!savedPartial) replay.RestoreDisplayStop(stop);
        var baseline = replay.Evaluate(Stopped, finalizePartialWindows: false);
        var canFinalize = !InvalidData && Assessments.All(assessment => assessment.EarlyStop is null
            || savedPartial && assessment.EarlyStop is { HardLimit: false } early && assessment.PartialWindowTimes.Contains(early.Time));
        var calculated = replay.Evaluate(Stopped, finalizePartialWindows: canFinalize);
        if (savedPartial)
        {
            replay.RestoreDisplayStop(stop);
            calculated = replay.Evaluate(Stopped, finalizePartialWindows: false);
        }
        return (baseline, calculated, savedPartial);
    }

    private void RestoreSavedChannels(List<Waveform> waves, IReadOnlyList<Waveform> raw)
    {
        foreach (var saved in Assessments.Where(saved => !waves.Any(wave => wave.Channel == saved.Channel)))
        {
            var index = Array.FindIndex(Channels, channel => channel.Name == saved.Channel);
            if (index >= 0) waves.Add(raw[index] with { Quality = (saved with { OriginalTimes = raw[index].Times ?? [] }).Encode() });
        }
    }

    private static void ApplyReplayWarning(List<Waveform> waves, bool changed)
    {
        if (changed)
        {
            const string warning = "Neuberechnete Auswertung weicht von der gespeicherten Bewertung ab. Gespeicherte Bewertung und Grenzverletzungen bleiben maßgeblich.";
            if (waves.Count > 0) waves[0] = waves[0] with { DisplayWarning = warning };
        }
    }

    private bool AssessmentChanged(IReadOnlyList<EnvelopeTraceMetadata> calculated)
        => Assessments.Where(saved => saved.Curve != "Messwert-Sicherheitsgrenze").Any(saved => calculated.FirstOrDefault(channel => channel.Channel == saved.Channel) is not { } current
            || saved.ViolationCount != current.ViolationCount || saved.MaximumDeviation != current.MaximumDeviation || (saved.EarlyStop is not { HardLimit: true } && saved.Complete != current.Complete)
            || saved.EvaluationStartTime != current.EvaluationStartTime
            || JsonSerializer.Serialize(saved.Details) != JsonSerializer.Serialize(current.Details)
            || JsonSerializer.Serialize(saved.SuppressedSlopes) != JsonSerializer.Serialize(current.SuppressedSlopes));

    private void ValidateRaw(IReadOnlyList<Waveform> raw)
    {
        if (raw.Count != Channels.Length || raw.Any(wave => wave.Count > MaxPoints || wave.TimeValues is null
            || wave.Count != raw[0].Count || wave.TimeValues.Count != wave.Count || AssessedRawPoints > wave.Count))
            throw new FormatException("Rohmesswerte und Aufnahme-Momentaufnahme passen nicht zusammen.");
    }

    public WaveformSet AddMeasurements(IEnumerable<Waveform> evaluated, IReadOnlyList<Waveform> raw)
    {
        ValidateRaw(raw);
        var waves = evaluated.ToList();
        for (var index = 0; index < raw.Count; index++)
        {
            var channel = Channels[index]; var source = raw[index];
            if (Slope is not null || !waves.Any(wave => wave.Channel == channel.Name))
                waves.Add(source with { Channel = channel.Name + " · Messwert", Quality = null });
            AddEvaluationStart(waves, source, channel);
            AddConstant(waves, source, channel.Name + " · Sicherheit Untergrenze", channel.SafetyMinimum);
            AddConstant(waves, source, channel.Name + " · Sicherheit Obergrenze", channel.SafetyMaximum);
            if (AssessedRawPoints > 0 && Assessments.FirstOrDefault(saved => saved.Channel == channel.Name)?.EarlyStop
                is { HardLimit: true } stop && stop.Channel == channel.Name
                && !waves.Any(wave => wave.Channel == channel.Name + " · Sicherheitsabbruch"))
                waves.Add(new(channel.Name + " · Sicherheitsabbruch", channel.Unit, 0, source.Start, [stop.Value], [stop.Time]));
            if (index == 0 && Target is { } target)
            {
                AddConstant(waves, source, channel.Name + " · Zielband Untergrenze", target.Minimum);
                AddConstant(waves, source, channel.Name + " · Zielband Obergrenze", target.Maximum);
            }

        }
        return new(waves);
    }

    private void AddEvaluationStart(List<Waveform> waves, Waveform source, TraceReplayChannel channel)
    {
        if (channel.SlopeStartMinimum is null && !Channels.Any(candidate => candidate.SharedSlopeTrigger)) return;
        var start = Assessments.FirstOrDefault(saved => saved.Channel == channel.Name)?.EvaluationStartTime;
        if (start is not { } time) return;
        var index = FindSample(source.TimeValues!, time);
        if (index >= 0)
            waves.Add(new(channel.Name + " · Auswertungsstart", channel.Unit, 0, source.Start, [source.Values[index]], [time]));
    }

    private static int FindSample(IReadOnlyList<double> times, double time)
    {
        var low = 0;
        var high = times.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (times[middle] == time) return middle;
            if (times[middle] < time) low = middle + 1;
            else high = middle - 1;
        }
        return -1;
    }

    private static void AddConstant(List<Waveform> waves, Waveform source, string name, double? value)
    {
        if (value is not { } bound) return;
        waves.Add(new(name, source.Unit, 0, source.Start, Enumerable.Repeat(bound, source.Count).ToArray(), source.Times));
    }

    public static WaveformSet ForDisplay(WaveformSet data)
        => data.Recording is { } recording
            ? Parse(recording.Snapshot).AddMeasurements(data.Channels, recording.RawChannels) : data;
}
