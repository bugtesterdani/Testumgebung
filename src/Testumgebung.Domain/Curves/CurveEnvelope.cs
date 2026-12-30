using Testumgebung.Contracts;

namespace Testumgebung.Domain.Curves;

/// <summary>Frozen piecewise-linear limits; no endpoint extrapolation and no implicit unit conversion.</summary>
public sealed class CurveEnvelope
{
    private readonly double[] _times, _lower, _upper;
    public string Key { get; }
    public string Hash { get; }
    public IReadOnlyList<double> Times => _times;
    internal FrozenTraceCurve Freeze() => new(Key, Hash, _times.ToArray(), _lower.ToArray(), _upper.ToArray());
    public CurveEnvelope(CurveDefinition curve, string unit)
    {
        ValidateDefinition(curve);
        var lower = FindChannel(curve, "Untergrenze");
        var upper = FindChannel(curve, "Obergrenze");
        ValidateChannels(curve, lower, upper, unit);
        _times = Enumerable.Range(0, curve.Count).Select(curve.TimeOf).ToArray();
        _lower = lower.Samples.ToArray(); _upper = upper.Samples.ToArray();
        for (var index = 0; index < _times.Length; index++) ValidatePoint(index);
        Key = curve.Key; Hash = curve.ContentHash();
    }
    private static void ValidateDefinition(CurveDefinition curve)
    {
        if (curve.Count is < 2 or > 10000) throw new ArgumentException("Grenzkurve benötigt 2 bis 10000 Stützpunkte.");
        if (curve.Quality is not null) throw new ArgumentException("Grenzkurve hat einen Qualitätshinweis und muss zuerst bereinigt werden.");
        if (curve.Times is null && (!double.IsFinite(curve.SampleRate) || curve.SampleRate <= 0)) throw new ArgumentException("Grenzkurve benötigt eine gültige Zeitbasis.");
    }
    private static CurveChannel FindChannel(CurveDefinition curve, string name)
        => curve.Channels.SingleOrDefault(curveChannel => curveChannel.Id.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"Grenzkurvenkanal {name} fehlt.");
    private static void ValidateChannels(CurveDefinition curve, CurveChannel lower, CurveChannel upper, string unit)
    {
        if (lower.Unit != unit || upper.Unit != unit) throw new ArgumentException("Einheit der Grenzkurven passt nicht zur Aufnahme.");
        if (lower.Samples.Length != curve.Count || upper.Samples.Length != curve.Count || (curve.Times is { } samples && samples.Length != curve.Count))
            throw new ArgumentException("Grenzkurve hat inkonsistente Kanallängen.");
    }
    private void ValidatePoint(int pointIndex)
    {
        if (!double.IsFinite(_times[pointIndex]) || !double.IsFinite(_lower[pointIndex]) || !double.IsFinite(_upper[pointIndex]) || _lower[pointIndex] > _upper[pointIndex])
            throw new ArgumentException("Grenzkurve enthält ungültige Werte oder eine Untergrenze oberhalb der Obergrenze.");
        if (_times[pointIndex] < 0 || (pointIndex > 0 && _times[pointIndex] <= _times[pointIndex - 1])) throw new ArgumentException("Grenzkurvenzeiten müssen nichtnegativ und streng steigend sein.");
    }
    public (double Lower, double Upper) At(double time)
    {
        if (!double.IsFinite(time) || time < _times[0] || time > _times[^1]) throw new ArgumentException("Messpunkt außerhalb des definierten Grenzkurvenbereichs; keine Extrapolation.");
        return (Interpolate(_times, _lower, time), Interpolate(_times, _upper, time));
    }
    public IEnumerable<double> Checkpoints(double start, double end)
    {
        yield return start;
        var found = Array.BinarySearch(_times, start);
        var first = Math.Max(1, found >= 0 ? found : ~found);
        for (var index = first; index < _times.Length && _times[index - 1] <= end; index++)
        {
            if (_times[index] > start && _times[index] < end) yield return _times[index];
            foreach (var values in new[] { _lower, _upper })
            {
                if (Math.Sign(values[index - 1]) == Math.Sign(values[index])) continue;
                // Scaled weights avoid overflow when limits have opposite signs.
                var scale = Math.Max(Math.Abs(values[index - 1]), Math.Abs(values[index]));
                var left = Math.Abs(values[index - 1]) / scale; var right = Math.Abs(values[index]) / scale;
                var zero = _times[index - 1] + (_times[index] - _times[index - 1]) * (left / (left + right));
                if (zero > start && zero < end) yield return zero;
            }
        }
        yield return end;
    }
    public static double Interpolate(IReadOnlyList<double> times, IReadOnlyList<double> values, double time)
    {
        var low = 0; var high = times.Count - 1;
        while (high - low > 1) { var middle = (low + high) / 2; if (times[middle] <= time) low = middle; else high = middle; }
        var factor = Math.Clamp((time - times[low]) / (times[high] - times[low]), 0, 1);
        return values[low] * (1 - factor) + values[high] * factor;
    }
}

public sealed record TraceChannelDefinition(string Name, string Unit, CurveDefinition? Limits)
{
    public CurveDefinition? AbortLimits { get; init; }
    public double? SafetyMinimum { get; init; }
    public double? SafetyMaximum { get; init; }
    public double? SlopeStartMinimum { get; init; }
    public bool SlopeStartFalling { get; init; }
    public double? SlopeStartHysteresis { get; init; }
    public bool SharedSlopeTrigger { get; init; }
    internal bool UsesExtendedTrigger => SlopeStartFalling || SlopeStartHysteresis is not null || SharedSlopeTrigger;
}
public sealed record TraceEvaluation(WaveformSet Data, IReadOnlyList<EnvelopeTraceMetadata> Channels, bool Complete)
{
    public EnvelopeEarlyStop? EarlyStop { get; init; }
    public bool Finished { get; init; }
    public string? IncompleteReason { get; init; }
    public string? ConfigurationWarning { get; init; }
    public bool TargetReached { get; init; }
    public bool Passed => EarlyStop is null && Complete && Channels.All(envelopeTraceMetadata => envelopeTraceMetadata.ViolationCount == 0);
    public int Violations => Channels.Sum(envelopeTraceMetadata => envelopeTraceMetadata.ViolationCount);
}

public sealed record TraceTargetBand(double Minimum, double Maximum, int ConsecutivePoints)
{
    internal void Validate(int maxPoints)
    {
        if (!double.IsFinite(Minimum) || !double.IsFinite(Maximum) || Minimum > Maximum)
            throw new ArgumentException("Zielband benötigt endliche Grenzen mit Untergrenze ≤ Obergrenze.");
        if (ConsecutivePoints < 2 || ConsecutivePoints > maxPoints)
            throw new ArgumentException("Zielband benötigt mindestens zwei aufeinanderfolgende Messpunkte innerhalb des Punktlimits.");
    }
}

/// <summary>One finite recording with a common receipt-time base for all channels.</summary>
internal sealed class EnvelopeRecording
{
    private readonly HashSet<string> _queries = new(StringComparer.Ordinal);
    public bool RegisterQuery(string stepId) => !_queries.Add(stepId);
    private readonly TraceChannelDefinition[] _channels;
    private readonly CurveEnvelope[] _envelopes;
    private readonly SlopeLimits? _slope;
    private readonly FormulaLimits? _formula;
    private readonly Dictionary<double, (double Lower, double Upper)> _formulaBounds = [];
    private readonly List<double>[] _slopeTimes;
    private readonly double?[] _partialWindowTimes;
    private readonly int[] _slopeStarts;
    private readonly bool _hasSlopeTrigger;
    private readonly SlopeTriggerState[] _triggers;
    private readonly int _sharedTriggerChannel;
    private double? _sharedTriggerTime;
    private readonly List<double>[]? _channelTimes;
    private double[]? _hardStopTimes;
    private double? _evaluationStart;
    private int _pendingSlopeStarts;
    private readonly List<double>[] _slopes;
    private readonly SlopeSampleFilter[] _slopeFilters;
    private readonly CurveEnvelope?[] _abortEnvelopes;
    private readonly List<double> _times = [];
    private readonly List<double>[] _values;
    private double[]? _hardStopValues;
    private readonly DateTimeOffset _wallStart;
    private readonly DateTimeOffset _monotonicStart;
    private DateTimeOffset? _pausedAt;
    private TimeSpan _pausedDuration;
    private readonly int _maxPoints, _minimumPoints;
    private readonly double _maxGap, _minimumDuration;
    private readonly bool _touchAllowed;
    private bool _faulted;
    private readonly StopMargin? _stopMargin;
    private readonly double? _duration;
    private readonly TraceTargetBand? _target;
    private readonly bool _captureSource;
    private int _targetStreak;
    public bool TargetReached { get; private set; }
    public bool HasViolation { get; private set; }
    private bool IndependentTimes => _channelTimes is not null;
    private List<double> TimesFor(int channel) => _channelTimes?[channel] ?? _times;
    private double LastCoveredTime => IndependentTimes ? _channelTimes!.Min(times => times[^1]) : _times[^1];
    public bool Ended => EarlyStop is not null || TargetReached || (EndTime is { } end && _times.Count > 1 && LastCoveredTime >= end - TimeTolerance(end));
    public double? EndTime => _duration is { } duration && _evaluationStart is { } start ? start + duration : null;
    public EnvelopeEarlyStop? EarlyStop { get; private set; }
    private DateTimeOffset _lastPreview;
    public EnvelopeRecording(IReadOnlyList<TraceChannelDefinition> channels, DateTimeOffset wallStart, DateTimeOffset monotonicStart, int maxPoints, double maxGap, double minimumDuration, bool touchAllowed, double? stopPercent, double? duration, SlopeLimits? slope, FormulaLimits? formula, double? stopAbsolute, int minimumPoints, TraceTargetBand? target, bool captureSource = true, bool independentTimes = false)
    {
        _captureSource = captureSource;
        ValidateChannels(channels);
        ValidateAcquisition(maxPoints, maxGap, minimumDuration);
        if (minimumPoints < 2 || minimumPoints > maxPoints) throw new ArgumentOutOfRangeException(nameof(minimumPoints));
        _minimumPoints = minimumPoints;
        _stopMargin = StopMargin.Create(stopPercent, stopAbsolute);
        _slope = slope;
        _channelTimes = CreateChannelTimes(channels, independentTimes, slope);
        ValidateLimitMode(slope, formula, maxPoints, touchAllowed);
        _formula = formula;
        _channels = channels.ToArray();
        _hasSlopeTrigger = channels.Any(channel => channel.SlopeStartMinimum is not null);
        ValidateSlopeTriggers(channels, slope);
        _triggers = channels.Select(channel => new SlopeTriggerState(channel)).ToArray();
        _sharedTriggerChannel = Array.FindIndex(_channels, channel => channel.SharedSlopeTrigger);
        _slopeStarts = Enumerable.Repeat(-1, channels.Count).ToArray();
        _pendingSlopeStarts = channels.Count;
        _evaluationStart = _hasSlopeTrigger || independentTimes ? null : 0;
        _slopeTimes = channels.Select(_ => new List<double>()).ToArray();
        _partialWindowTimes = new double?[channels.Count];
        _envelopes = CreateEnvelopes(channels, slope, formula);
        _abortEnvelopes = CreateAbortEnvelopes(channels, slope, formula);
        ValidateDuration(duration, minimumDuration);
        _duration = duration;
        target?.Validate(maxPoints);
        _target = target;
        _values = channels.Select(_ => new List<double>()).ToArray();
        _wallStart = wallStart; _monotonicStart = monotonicStart;
        _slopes = channels.Select(_ => new List<double>()).ToArray();
        _slopeFilters = CreateSlopeFilters(slope, channels.Count);
        _maxPoints = maxPoints; _maxGap = maxGap; _minimumDuration = minimumDuration; _touchAllowed = touchAllowed;
    }
    private static List<double>[]? CreateChannelTimes(IReadOnlyList<TraceChannelDefinition> channels, bool independentTimes, SlopeLimits? slope)
    {
        if (independentTimes && slope is null)
            throw new ArgumentException("Kanalgenaue Messzeit erfordert Steigungsauswertung.");
        return independentTimes ? channels.Select(_ => new List<double>()).ToArray() : null;
    }

    private static void ValidateLimitMode(SlopeLimits? slope, FormulaLimits? formula, int maxPoints, bool touchAllowed)
    {
        if (formula is not null && slope is not null)
            throw new ArgumentException("Für die Aufnahme entweder Formelgrenzen oder Steigungsgrenzen wählen.");
        slope?.Validate(maxPoints);
        slope?.ValidateThresholdRange(touchAllowed);
    }

    private static CurveEnvelope[] CreateEnvelopes(IReadOnlyList<TraceChannelDefinition> channels, SlopeLimits? slope, FormulaLimits? formula)
        => slope is null && formula is null
            ? channels.Select(channel => new CurveEnvelope(
                channel.Limits ?? throw new ArgumentException("Je Messkanal eine Grenzkurve angeben."), channel.Unit)).ToArray()
            : [];

    private static CurveEnvelope?[] CreateAbortEnvelopes(IReadOnlyList<TraceChannelDefinition> channels, SlopeLimits? slope, FormulaLimits? formula)
        => channels.Select(channel => slope is null && formula is null && channel.AbortLimits is { } limits
            ? new CurveEnvelope(limits, channel.Unit) : null).ToArray();

    private static SlopeSampleFilter[] CreateSlopeFilters(SlopeLimits? limits, int channelCount)
        => limits is null ? [] : Enumerable.Range(0, channelCount).Select(_ => new SlopeSampleFilter(limits)).ToArray();

    private static void ValidateChannels(IReadOnlyList<TraceChannelDefinition> channels)
    {
        if (channels.Any(channel => !double.IsFinite(channel.SafetyMinimum ?? 0) || !double.IsFinite(channel.SafetyMaximum ?? 0)
            || channel.SafetyMinimum > channel.SafetyMaximum))
            throw new ArgumentException("Sicherheitsgrenzen müssen endlich und in aufsteigender Reihenfolge sein.");
        if (channels.Count is < 1 or > 8 || channels.Select(traceChannelDefinition => traceChannelDefinition.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != channels.Count || channels.Any(traceChannelDefinition => string.IsNullOrWhiteSpace(traceChannelDefinition.Name) || traceChannelDefinition.Name.Contains(" · ", StringComparison.Ordinal)))
            throw new ArgumentException("1 bis 8 eindeutig benannte Messkanäle erforderlich.");
    }
    private static void ValidateSlopeTriggers(IReadOnlyList<TraceChannelDefinition> channels, SlopeLimits? slope)
    {
        foreach (var channel in channels) SlopeTriggerState.Validate(channel, slope is not null);
        var shared = channels.Where(channel => channel.SharedSlopeTrigger).ToArray();
        if (shared.Length > 1 || shared.Length == 1 && channels.Count(channel => channel.SlopeStartMinimum is not null) != 1)
            throw new ArgumentException("Gemeinsamer Trigger benötigt genau einen Kanal mit Startmesswert.");
    }

    private static void ValidateAcquisition(int maxPoints, double maxGap, double minimumDuration)
    {
        if (maxPoints is < 2 or > 100000 || !double.IsFinite(maxGap) || maxGap <= 0 || !double.IsFinite(minimumDuration) || minimumDuration < 0)
            throw new ArgumentException("Punktlimit 2..100000, maximale Lücke > 0 und Mindestdauer >= 0 angeben.");
    }
    private void ValidateDuration(double? duration, double minimumDuration)
    {
        if (duration is not { } value) return;
        if (!double.IsFinite(value) || value <= 0 || minimumDuration > value)
            throw new ArgumentException("Messdauer muss endlich und > 0 sein und mindestens der Mindestdauer entsprechen.");
        foreach (var envelope in AllEnvelopes()) { _ = envelope.At(0); _ = envelope.At(value); }
    }
    private static double TimeTolerance(double value) => Math.Max(1, value) * 1e-12;
    public void CheckUnits(IReadOnlyList<string> units)
    {
        if (units.Count != _channels.Length || units.Where((unit, index) => unit != _channels[index].Unit).Any()) throw new ArgumentException("Geräteeinheiten passen nicht zur Aufnahme; keine automatische Umrechnung.");
    }
    public void Invalidate() => _faulted = true;
    public bool IsPaused => _pausedAt.HasValue;

    public void SetPaused(bool paused, DateTimeOffset now)
    {
        if (paused)
            _pausedAt ??= now;
        else if (_pausedAt is { } pausedAt)
        {
            _pausedDuration += now - pausedAt;
            _pausedAt = null;
        }
    }

    public double Elapsed(DateTimeOffset now) => ((_pausedAt ?? now) - _monotonicStart - _pausedDuration).TotalSeconds;
    public bool Add(double time, IReadOnlyList<double> values, DateTimeOffset now, IReadOnlyList<double>? channelTimes = null)
    {
        if (IndependentTimes != (channelTimes is not null)) throw new ArgumentException("Messzeitmodus passt nicht zur Aufnahme.");
        if (channelTimes is not null) time = channelTimes.Max();
        else if (EndTime is { } end && Math.Abs(time - end) <= TimeTolerance(end)) time = end;
        try
        {
            if (PrepareSample(time, values, channelTimes)) return true;
        }
        catch { _faulted = true; throw; }
        AppendSample(time, values, channelTimes);
        var alreadyFailed = HasViolation;
        if (_formula is not null) CheckFormulaPoint(time, values);
        else if (_slope is null) CheckSegment();
        else
        {
            try { CheckSlope(_slope); }
            catch { _faulted = true; throw; }
        }
        CheckTarget(time, values[0]);
        if (Ended || (HasViolation && !alreadyFailed)) return true;
        if (_times.Count > 2 && now - _lastPreview < TimeSpan.FromMilliseconds(250)) return false;
        _lastPreview = now; return true;
    }
    private bool PrepareSample(double time, IReadOnlyList<double> values, IReadOnlyList<double>? channelTimes)
    {
        Validate(time, values);
        if (channelTimes is not null) ValidateChannelTimes(channelTimes);
        if (CheckHardLimit(time, values, channelTimes))
        {
            _hardStopValues = values.ToArray();
            _hardStopTimes = channelTimes?.ToArray();
            return true;
        }

        foreach (var envelope in AllEnvelopes()) _ = envelope.At(time);
        if (_formula is not null) _formulaBounds.Add(time, _formula.At(time));
        return false;
    }

    private void AppendSample(double time, IReadOnlyList<double> values, IReadOnlyList<double>? channelTimes)
    {
        _times.Add(time);
        for (var index = 0; index < values.Count; index++)
        {
            _values[index].Add(values[index]);
            if (channelTimes is not null) _channelTimes![index].Add(channelTimes[index]);
        }
    }

    private void ValidateChannelTimes(IReadOnlyList<double> times)
    {
        if (times.Count != _channels.Length) throw new ArgumentException("Je Kanal einen Messzeitpunkt angeben.");
        for (var channel = 0; channel < times.Count; channel++)
        {
            var time = times[channel];
            var previous = TimesFor(channel);
            if (!double.IsFinite(time) || time < 0 || (previous.Count > 0
                && (time <= previous[^1] || time - previous[^1] > _maxGap + TimeTolerance(_maxGap))))
                throw new ArgumentException($"Ungültiger Messzeitpunkt oder maximale Messlücke für Kanal {_channels[channel].Name}.");
        }
    }

    private bool CheckHardLimit(double time, IReadOnlyList<double> values, IReadOnlyList<double>? channelTimes)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var channel = _channels[index];
            var lower = channel.SafetyMinimum ?? double.MinValue;
            var upper = channel.SafetyMaximum ?? double.MaxValue;
            var value = values[index];
            if (value >= lower && value <= upper) continue;
            EarlyStop = new(0, channel.Name, channelTimes?[index] ?? time, value, lower, upper) { HardLimit = true };
            HasViolation = true;
            return true;
        }
        return false;
    }

    private void CheckTarget(double time, double value)
    {
        if (_target is not { } target || EarlyStop is not null) return;
        if (_evaluationStart is null) return;
        _targetStreak = value >= target.Minimum && value <= target.Maximum ? _targetStreak + 1 : 0;
        TargetReached = TargetHasSufficientData() && _targetStreak >= target.ConsecutivePoints
            && (IndependentTimes ? LastCoveredTime : time) - (_hasSlopeTrigger || IndependentTimes ? _evaluationStart!.Value : _times[0]) + TimeTolerance(_minimumDuration) >= _minimumDuration;
    }

    private bool TargetHasSufficientData()
        => !_hasSlopeTrigger ? _times.Count >= _minimumPoints
            : _times.Count - _slopeStarts.Max() >= _minimumPoints && _slopeFilters.All(filter => filter.HasUsableWindow);

    private void Validate(double time, IReadOnlyList<double> values)
    {
        // Display replay must consume all saved samples, even if current target rules end earlier.
        if (_captureSource && Ended) throw new InvalidOperationException("Aufnahme ist bereits beendet.");
        if (!IndependentTimes && EndTime is { } duration && time > duration) throw new ArgumentException("Messzeit liegt nach der eingestellten Aufnahmedauer.");
        if (_faulted) throw new InvalidOperationException("Aufnahme ist nach einem Datenfehler ungültig; neu starten.");
        if (_times.Count >= _maxPoints) throw new InvalidOperationException("Maximale Messpunktzahl erreicht.");
        if (values.Count != _channels.Length || values.Any(value => !double.IsFinite(value)) || !double.IsFinite(time) || time < 0)
            throw new ArgumentException("Für jeden Kanal einen endlichen Messwert und eine nichtnegative Zeit angeben.");
        if (_times.Count > 0) ValidateTimeGap(time);
    }
    private void ValidateTimeGap(double time)
    {
        var previous = _times[^1];
        var gap = time - previous;
        if (gap <= 0)
            throw new ArgumentException($"Messzeitpunkt steigt nicht: aktuell {time:G9} s, zuvor {previous:G9} s.");
        if (gap > _maxGap + TimeTolerance(_maxGap))
            throw new ArgumentException($"Maximale Messlücke überschritten: {gap:G9} s gemessen, {_maxGap:G9} s zulässig.");
    }

    internal void RestoreDisplayStop(EnvelopeEarlyStop? stop)
    {
        if (_captureSource) throw new InvalidOperationException("Nur für die Anzeige-Rekonstruktion.");
        EarlyStop = stop;
    }

    public TraceEvaluation Evaluate(bool stopped, bool finalizePartialWindows = true)
    {
        if (finalizePartialWindows && stopped) FinalizePartialSlope();
        var evaluation = EvaluateQuality(stopped) with
        {
            ConfigurationWarning = _slope is { InitialExceptionCount: > 0, InitialExceptionWindow: null }
                ? "Anlaufphase unbegrenzt (bestehende Konfiguration ohne Anlaufdauer)." : null
        };
        if (EarlyStop is { HardLimit: true } hardStop) evaluation = WithHardStopSample(evaluation, hardStop);
        return _captureSource ? evaluation with { Data = evaluation.Data with { Recording = CaptureSource(evaluation, stopped) } } : evaluation;
    }

    private TraceRecordingData CaptureSource(TraceEvaluation evaluation, bool stopped)
    {
        var channels = CaptureRawChannels();
        var snapshot = new TraceRecordingSnapshot(
            CaptureAlgorithmVersion(), CaptureReplayChannels(),
            _slope, _formula?.LowerSource, _formula?.UpperSource, _duration, _touchAllowed,
            _maxPoints, _maxGap, _minimumPoints, _minimumDuration, _target,
            _stopMargin is { Absolute: false } percent ? percent.Value : null,
            _stopMargin is { Absolute: true } absolute ? absolute.Value : null,
            _times.Count, stopped, evaluation.Complete,
            evaluation.Channels.Select(metadata => metadata with { OriginalTimes = [] }).ToArray()) { InvalidData = _faulted, IndependentTimes = IndependentTimes };
        return new(System.Text.Json.JsonSerializer.Serialize(snapshot), channels);
    }

    private Waveform[] CaptureRawChannels()
    {
        var hardStop = EarlyStop is { HardLimit: true };
        var sharedTimes = IndependentTimes ? null : RawTimes(0);
        return _channels.Select((channel, index) => new Waveform(channel.Name, channel.Unit, 0, _wallStart,
            hardStop ? [.. _values[index], _hardStopValues![index]] : _values[index].ToArray(),
            sharedTimes ?? RawTimes(index))).ToArray();
    }

    private int CaptureAlgorithmVersion()
        => IndependentTimes ? TraceRecordingSnapshot.IndependentTimeAlgorithmVersion
            : _channels.Any(channel => channel.UsesExtendedTrigger) ? TraceRecordingSnapshot.ExtendedTriggerAlgorithmVersion
            : _hasSlopeTrigger ? TraceRecordingSnapshot.TriggerAlgorithmVersion : TraceRecordingSnapshot.CurrentAlgorithmVersion;

    private TraceReplayChannel[] CaptureReplayChannels()
        => _channels.Select((channel, index) => new TraceReplayChannel(channel.Name, channel.Unit,
            _envelopes.Length > index ? _envelopes[index].Freeze() : null, _abortEnvelopes[index]?.Freeze(),
            channel.SafetyMinimum, channel.SafetyMaximum)
        {
            SlopeStartMinimum = channel.SlopeStartMinimum, SlopeStartFalling = channel.SlopeStartFalling,
            SlopeStartHysteresis = channel.SlopeStartHysteresis, SharedSlopeTrigger = channel.SharedSlopeTrigger
        }).ToArray();

    private double[] RawTimes(int channel) => EarlyStop is { HardLimit: true } stop
        ? [.. TimesFor(channel), _hardStopTimes?[channel] ?? stop.Time] : TimesFor(channel).ToArray();

    private TraceEvaluation EvaluateQuality(bool stopped)
    {
        var reason = IncompleteReason(stopped);
        var complete = EarlyStop is null && reason is null;
        if (_slope is { } slope) return EvaluateSlopes(slope, complete) with { IncompleteReason = reason };
        if (_times.Count == 0) return new(new([]), [], false) { IncompleteReason = reason };
        var grid = _formula is not null ? _times.ToArray() : AllEnvelopes().SelectMany(curveEnvelope => curveEnvelope.Times).Concat(EarlyStop is { } early ? new[] { early.Time } : []).Where(concat => concat >= _times[0] && concat <= _times[^1]).Concat(_times).Distinct().Order().ToArray();
        var waves = new List<Waveform>(); var metadata = new List<EnvelopeTraceMetadata>();
        for (var channel = 0; channel < _channels.Length; channel++)
        {
            EvaluateChannel(channel, grid, complete, waves, metadata);
            AppendAbortLines(channel, grid, waves);
        }
        return new(new(waves), metadata, complete) { EarlyStop = EarlyStop, Finished = Ended, IncompleteReason = reason, TargetReached = TargetReached };
    }
    private TraceEvaluation WithHardStopSample(TraceEvaluation evaluation, EnvelopeEarlyStop stop)
    {
        if (evaluation.Channels.Count == 0) return EvaluateRawHardStop(stop);

        var channel = _channels.First(definition => definition.Name == stop.Channel);
        var sample = new Waveform(channel.Name + " · Sicherheitsabbruch", channel.Unit, 0, _wallStart, [stop.Value], [stop.Time]);
        return evaluation with { Data = new([.. evaluation.Data.Channels, sample]) };
    }

    private TraceEvaluation EvaluateRawHardStop(EnvelopeEarlyStop stop)
    {
        var metadata = _channels.Select((channel, index) => new EnvelopeTraceMetadata("Messwert-Sicherheitsgrenze", "", channel.Name,
            RawTimes(index), [], 0, 0, false) { EarlyStop = stop, PlannedDuration = _duration }).ToArray();
        var waves = _channels.Select((channel, index) => new Waveform(channel.Name, channel.Unit, 0, _wallStart,
            [.. _values[index], _hardStopValues![index]], RawTimes(index), metadata[index].Encode())).ToArray();
        return new(new(waves), metadata, false) { EarlyStop = stop, Finished = true };
    }

    private void CheckSlope(SlopeLimits limits)
    {
        Span<SlopeCandidate> candidates = stackalloc SlopeCandidate[_channels.Length];
        var used = 0;
        if (_sharedTriggerChannel >= 0 && _sharedTriggerTime is null &&
            _triggers[_sharedTriggerChannel].Observe(_values[_sharedTriggerChannel][^1]))
            _sharedTriggerTime = TimesFor(_sharedTriggerChannel)[^1];
        for (var channel = 0; channel < _channels.Length; channel++)
        {
            if (_slopeStarts[channel] < 0 && ReachedStart(channel))
                BeginSlopeChannel(channel);
            var count = SlopePointCount(channel);
            if (limits.IsWindowEnd(count))
                candidates[used++] = CalculateSlope(channel, _times.Count - limits.Points);
        }
        // Validate all concurrent windows before committing any filter state.
        AppendSlopes(limits, candidates[..used]);
    }

    private void BeginSlopeChannel(int channel)
    {
        _slopeStarts[channel] = _times.Count - 1;
        if (--_pendingSlopeStarts != 0 || (!_hasSlopeTrigger && !IndependentTimes)) return;
        var start = _times[^1];
        if (_duration is { } duration && (!double.IsFinite(start + duration) || start + duration <= start))
            throw new ArgumentException("Messzeit plus Aufnahmedauer liegt außerhalb des darstellbaren Zeitbereichs.");
        _evaluationStart = start;
    }

    private bool ReachedStart(int channel)
        => _sharedTriggerChannel >= 0 ? _sharedTriggerTime is { } trigger && TimesFor(channel)[^1] >= trigger
            : _triggers[channel].Observe(_values[channel][^1]);

    private int SlopePointCount(int channel)
        => _slopeStarts[channel] < 0 ? 0 : _times.Count - _slopeStarts[channel];

    private void FinalizePartialSlope()
    {
        if (_slope is not { Mode: SlopeWindowMode.Disjoint } limits || _faulted || EarlyStop is not null) return;
        try { FinalizeSlopeWindows(limits); }
        catch { _faulted = true; throw; }
    }

    private void FinalizeSlopeWindows(SlopeLimits limits)
    {
        Span<SlopeCandidate> candidates = stackalloc SlopeCandidate[_channels.Length];
        var used = 0;
        for (var channel = 0; channel < _channels.Length; channel++)
        {
            var count = SlopePointCount(channel);
            var remainder = count % limits.Points;
            if (count < 2 || remainder == 0 || _partialWindowTimes[channel] is not null) continue;
            candidates[used++] = CalculateSlope(channel, _times.Count - Math.Max(2, remainder));
        }
        AppendSlopes(limits, candidates[..used]);
        foreach (var candidate in candidates[..used]) _partialWindowTimes[candidate.Channel] = TimesFor(candidate.Channel)[^1];
    }

    private readonly record struct SlopeCandidate(int Channel, int First, double Value);
    private SlopeCandidate CalculateSlope(int channel, int first)
    {
        var (start, value) = _slopeFilters[channel].Calculate(first, _times.Count - 1, TimesFor(channel), _values[channel]);
        return new(channel, start, value);
    }

    private void AppendSlopes(SlopeLimits limits, ReadOnlySpan<SlopeCandidate> candidates)
    {
        foreach (var candidate in candidates) AppendSlope(limits, candidate);
    }

    private void AppendSlope(SlopeLimits limits, SlopeCandidate candidate)
    {
        var channel = candidate.Channel;
        var last = _times.Count - 1;
        var time = TimesFor(channel)[last];
        var index = _slopeTimes[channel].Count;
        _slopeTimes[channel].Add(time);
        var evaluate = _slopeFilters[channel].Observe(candidate.First, last, candidate.Value, TimesFor(channel), _values[channel],
            index, _touchAllowed, _slopeStarts[channel]);
        _slopes[channel].Add(candidate.Value);
        if (!evaluate) return;
        HasViolation |= !Inside(candidate.Value, limits.Minimum, limits.Maximum);
        EarlyStop ??= _stopMargin?.Check(_channels[channel].Name, time, candidate.Value, limits.Minimum, limits.Maximum);
    }

    private TraceEvaluation EvaluateSlopes(SlopeLimits limits, bool complete)
    {
        if (!_hasSlopeTrigger && _slopeTimes.All(times => times.Count == 0) && !TargetReached)
            return new(new([]), [], false) { Finished = Ended };
        var waves = new List<Waveform>();
        var metadata = new List<EnvelopeTraceMetadata>();
        for (var channel = 0; channel < _channels.Length; channel++)
        {
            var definition = _channels[channel];
            var times = _slopeTimes[channel].ToArray();
            var lower = Enumerable.Repeat(limits.Minimum, times.Length).ToArray();
            var upper = Enumerable.Repeat(limits.Maximum, times.Length).ToArray();
            var values = _slopes[channel].ToArray();
            var details = new List<EnvelopeViolation>();
            for (var index = 0; index < values.Length; index++)
            {
                var value = values[index];
                if (!_slopeFilters[channel].SuppressedIndices.Contains(index) && !Inside(value, limits.Minimum, limits.Maximum))
                    details.Add(new(times[index], value, limits.Minimum, limits.Maximum,
                        Math.Max(0, Math.Max(limits.Minimum - value, value - limits.Maximum))));
            }

            var info = new EnvelopeTraceMetadata("Steigung", "", definition.Name, times,
                details.Select(detail => detail.Time).ToArray(), details.Count,
                details.Count == 0 ? 0 : details.Max(detail => detail.Deviation), complete)
                { Details = details, EarlyStop = EarlyStop, PlannedDuration = _duration, SuppressedSlopes = _slopeFilters[channel].Suppressed.ToArray(),
                  PartialWindowTimes = _partialWindowTimes[channel] is { } partial ? [partial] : [],
                  EvaluationStartTime = (definition.SlopeStartMinimum is not null || _sharedTriggerChannel >= 0) && _slopeStarts[channel] >= 0 ? TimesFor(channel)[_slopeStarts[channel]] : null };
            metadata.Add(info);
            var unit = definition.Unit + "/s";
            waves.Add(new(definition.Name, unit, 0, _wallStart, values, times, info.Encode()));
            waves.Add(new(definition.Name + " · Untergrenze (Steigung)", unit, 0, _wallStart, lower, times));
            waves.Add(new(definition.Name + " · Obergrenze (Steigung)", unit, 0, _wallStart, upper, times));
        }
        return new(new(waves), metadata, complete) { EarlyStop = EarlyStop, Finished = Ended, TargetReached = TargetReached };
    }

    private void EvaluateChannel(int channel, double[] grid, bool complete, List<Waveform> waves, List<EnvelopeTraceMetadata> metadata)
    {
        var definition = _channels[channel];
        var envelope = _formula is null ? _envelopes[channel] : null;
        var key = envelope?.Key ?? "Formelgrenzen";
        var measured = new double[grid.Length]; var lower = new double[grid.Length]; var upper = new double[grid.Length];
        var violations = new List<double>(); var details = new List<EnvelopeViolation>(); double maximum = 0;
        for (var index = 0; index < grid.Length; index++)
        {
            measured[index] = envelope is null ? _values[channel][index] : MeasuredAt(channel, grid[index]);
            (lower[index], upper[index]) = envelope is null ? _formulaBounds[grid[index]] : envelope.At(grid[index]);
            if (!Inside(measured[index], lower[index], upper[index]))
            {
                violations.Add(grid[index]); details.Add(new(grid[index], measured[index], lower[index], upper[index], Math.Max(0, Math.Max(lower[index] - measured[index], measured[index] - upper[index]))));
            }
            maximum = Math.Max(maximum, Math.Max(lower[index] - measured[index], measured[index] - upper[index]));
        }
        if (measured.Any(measured2 => !double.IsFinite(measured2)) || !double.IsFinite(maximum)) throw new ArgumentException("Wertebereich der Kurvenauswertung überschritten.");
        var info = new EnvelopeTraceMetadata(key, envelope?.Hash ?? "", definition.Name, _times.ToArray(), violations.ToArray(), violations.Count, maximum, complete) { Details = details, EarlyStop = EarlyStop, PlannedDuration = _duration };
        metadata.Add(info);
        waves.Add(new(definition.Name, definition.Unit, 0, _wallStart, measured, grid, info.Encode()));
        waves.Add(new(definition.Name + " · Untergrenze (" + key + ")", definition.Unit, 0, _wallStart, lower, grid));
        waves.Add(new(definition.Name + " · Obergrenze (" + key + ")", definition.Unit, 0, _wallStart, upper, grid));
    }
    private IEnumerable<CurveEnvelope> AllEnvelopes() => _envelopes.Concat(_abortEnvelopes.OfType<CurveEnvelope>());

    private void AppendAbortLines(int channel, double[] grid, List<Waveform> waves)
    {
        if (_abortEnvelopes[channel] is not { } limits) return;
        var definition = _channels[channel];
        var samples = grid.Select(limits.At).ToArray();
        waves.Add(new(definition.Name + " · Abbruch-Untergrenze (" + limits.Key + ")", definition.Unit, 0, _wallStart,
            samples.Select(bounds => bounds.Lower).ToArray(), grid));
        waves.Add(new(definition.Name + " · Abbruch-Obergrenze (" + limits.Key + ")", definition.Unit, 0, _wallStart,
            samples.Select(bounds => bounds.Upper).ToArray(), grid));
    }

    private void CheckFormulaPoint(double time, IReadOnlyList<double> values)
    {
        var (lower, upper) = _formulaBounds[time];
        for (var channel = 0; channel < values.Count; channel++)
        {
            var value = values[channel];
            HasViolation |= !Inside(value, lower, upper);
            EarlyStop = _stopMargin?.Check(_channels[channel].Name, time, value, lower, upper);
            if (EarlyStop is not null) return;
        }
    }

    /// <summary>Inspect only the newly received segment, including hidden violations between samples.</summary>
    private void CheckSegment()
    {
        var start = _times.Count > 1 ? _times[^2] : _times[0];
        var end = _times[^1];
        for (var channel = 0; channel < _channels.Length; channel++)
        {
            var normal = _envelopes[channel];
            if (!HasViolation)
                HasViolation = normal.Checkpoints(start, end).Any(time => IsNormalViolation(normal, channel, time));
            EarlyStop = FindEarlyStop(channel, start, end);
            if (EarlyStop is null) continue;
            HasViolation = true;
            return;
        }
    }

    private bool IsNormalViolation(CurveEnvelope envelope, int channel, double time)
    {
        var (lower, upper) = envelope.At(time);
        return !Inside(MeasuredAt(channel, time), lower, upper);
    }

    private EnvelopeEarlyStop? FindEarlyStop(int channel, double start, double end)
    {
        if (!_captureSource) return null;
        var abort = _abortEnvelopes[channel];
        var margin = abort is null ? _stopMargin : new StopMargin(0, false);
        if (margin is not { } stop) return null;
        var limits = abort ?? _envelopes[channel];
        foreach (var time in limits.Checkpoints(start, end).Distinct().Order())
        {
            var value = MeasuredAt(channel, time);
            var (lower, upper) = limits.At(time);
            if (stop.Check(_channels[channel].Name, time, value, lower, upper) is { } trigger)
                return trigger with { AbortCurve = abort?.Key };
        }
        return null;
    }

    private double MeasuredAt(int channel, double time) => _times.Count == 1 ? _values[channel][0]
        : CurveEnvelope.Interpolate(_times, _values[channel], time);

    private string? IncompleteReason(bool stopped)
    {
        if (_faulted) return "Messdaten ungültig: Aufnahme durch einen vorausgegangenen Datenfehler unterbrochen.";
        if (!stopped) return "Messdaten unvollständig: Aufnahme nicht regulär abgeschlossen.";
        if (SlopeIncompleteReason() is { } slopeReason) return slopeReason;
        var count = _hasSlopeTrigger ? _times.Count - _slopeStarts.Max() : _times.Count;
        if (count < _minimumPoints)
            return $"Messdaten unvollständig: {count} gültige Messpunkte vorhanden, mindestens {_minimumPoints} erforderlich.";
        var measuredDuration = LastCoveredTime - (_hasSlopeTrigger || IndependentTimes ? _evaluationStart!.Value : _times[0]);
        if (measuredDuration + TimeTolerance(_minimumDuration) < _minimumDuration)
            return $"Messdauer zu kurz: {measuredDuration:G6} s gemessen, mindestens {_minimumDuration:G6} s erforderlich.";
        if (EndTime is { } end && HasUncoveredWindow(end))
            return $"Zeitfenster nicht abgedeckt: {_times[0]:G6}..{_times[^1]:G6} s gemessen, {_evaluationStart:G6}..{end:G6} s erforderlich.";
        return _target is not null && !TargetReached ? "Messdaten unvollständig: stabiles Zielband wurde nicht erreicht." : null;
    }
    private string? SlopeIncompleteReason()
    {
        if (_hasSlopeTrigger && _evaluationStart is null)
            return "Messdaten unvollständig: mindestens eine Startschwelle wurde nicht erreicht.";
        if (_slope is null || (TargetReached && !_hasSlopeTrigger)) return null;
        var missing = _slopeFilters.FirstOrDefault(filter => !filter.HasUsableWindow);
        if (missing is null) return null;
        return missing.ExceptionCount > 0
            ? "Messdaten unvollständig: ausschließlich Anlaufausnahmen vorhanden."
            : "Messdaten unvollständig: kein Steigungsfenster vorhanden (zu wenige Messpunkte).";
    }

    private bool HasUncoveredWindow(double duration)
    {
        var tolerance = TimeTolerance(duration);
        return (!IndependentTimes && !_hasSlopeTrigger && _times[0] > tolerance) || (_target is null && LastCoveredTime < duration - tolerance);
    }

    private bool Inside(double value, double low, double high) => _touchAllowed ? value >= low && value <= high : value > low && value < high;
}

/// <summary>Run-owned, bounded recordings. A DUT cannot reuse another DUT's open capture.</summary>
public sealed class EnvelopeRecordings
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Owner, string Name), EnvelopeRecording> _recordings = [];
    public void Start(string owner, string name, IReadOnlyList<TraceChannelDefinition> channels, DateTimeOffset now, int maxPoints = 10000, double maxGap = 1, double minimumDuration = 0, bool touchAllowed = true, double? stopPercent = null, double? duration = null, SlopeLimits? slope = null, FormulaLimits? formula = null, double? stopAbsolute = null, int minimumPoints = 2, TraceTargetBand? target = null, bool independentTimes = false)
        => Start(owner, name, channels, now, now, maxPoints, maxGap, minimumDuration, touchAllowed, stopPercent, duration, slope, formula, stopAbsolute, minimumPoints, target, independentTimes);

    /// <summary>
    /// Behält den tatsächlichen Aufnahmebeginn als absoluten Kurvenzeitstempel.
    /// Alle folgenden Add-/SetPaused-Zeitwerte stammen aus derselben stetigen
    /// Zeitachse wie <paramref name="monotonicStart"/>.
    /// </summary>
    public void Start(string owner, string name, IReadOnlyList<TraceChannelDefinition> channels, DateTimeOffset wallStart, DateTimeOffset monotonicStart, int maxPoints = 10000, double maxGap = 1, double minimumDuration = 0, bool touchAllowed = true, double? stopPercent = null, double? duration = null, SlopeLimits? slope = null, FormulaLimits? formula = null, double? stopAbsolute = null, int minimumPoints = 2, TraceTargetBand? target = null, bool independentTimes = false)
    {
        lock (_gate)
        {
            _recordings.TryGetValue((owner, name), out var previous);
            if (string.IsNullOrWhiteSpace(name) || previous is { Ended: false }) throw new InvalidOperationException("Aufnahmekennung fehlt oder ist bereits aktiv.");
            if (previous is null && _recordings.Count >= 8) throw new InvalidOperationException("Maximal acht gleichzeitige Aufnahmen je Lauf.");
            // Validate the new recording before replacing the old, still-readable final result.
            var recording = new EnvelopeRecording(channels, wallStart, monotonicStart, maxPoints, maxGap, minimumDuration, touchAllowed, stopPercent, duration, slope, formula, stopAbsolute, minimumPoints, target, independentTimes: independentTimes);
            _recordings[(owner, name)] = recording;
        }
    }
    public TraceEvaluation? Add(string owner, string name, double? time, IReadOnlyList<double> values, DateTimeOffset now)
    {
        lock (_gate)
        {
            var recording = Get(owner, name);
            if (recording.IsPaused) return null;
            return recording.Add(time ?? recording.Elapsed(now), values, now) ? recording.Evaluate(recording.Ended) : null;
        }
    }
    public TraceEvaluation? AddMeasuredTimes(string owner, string name, IReadOnlyList<double> values,
        IReadOnlyList<DateTimeOffset> received, DateTimeOffset now)
    {
        lock (_gate)
        {
            var recording = Get(owner, name);
            if (recording.IsPaused) return null;
            var times = received.Select(recording.Elapsed).ToArray();
            return recording.Add(0, values, now, times) ? recording.Evaluate(recording.Ended) : null;
        }
    }

    public void CheckUnits(string owner, string name, IReadOnlyList<string> units) { lock (_gate) Get(owner, name).CheckUnits(units); }
    public void SetPaused(string owner, string name, bool paused, DateTimeOffset now)
    {
        lock (_gate)
        {
            var recording = Get(owner, name);
            if (!recording.Ended) recording.SetPaused(paused, now);
        }
    }
    public bool IsPaused(string owner, string name) { lock (_gate) return Get(owner, name).IsPaused; }
    public bool IsEnded(string owner, string name) { lock (_gate) return Get(owner, name).Ended; }
    public double? EndTime(string owner, string name) { lock (_gate) return Get(owner, name).EndTime; }
    /// <summary>Merkt die Abfrage bis zum Neustart/Entfernen der Aufnahme; true bei derselben StepId.</summary>
    public bool RegisterQuery(string owner, string name, string stepId)
    {
        lock (_gate) return Get(owner, name).RegisterQuery(stepId);
    }
    public bool TargetReached(string owner, string name) { lock (_gate) return Get(owner, name).TargetReached; }
    public bool HasViolation(string owner, string name) { lock (_gate) return Get(owner, name).HasViolation; }
    public void Invalidate(string owner, string name) { lock (_gate) { if (_recordings.TryGetValue((owner, name), out var recording)) recording.Invalidate(); } }
    public TraceEvaluation Stop(string owner, string name, bool complete = true)
    {
        lock (_gate) { var recording = Get(owner, name); _recordings.Remove((owner, name)); return recording.Evaluate(complete); }
    }
    private EnvelopeRecording Get(string owner, string name) => _recordings.GetValueOrDefault((owner, name)) ?? throw new InvalidOperationException("Aufnahme nicht aktiv oder gehört zu einem anderen Prüfling.");
    private static TraceEvaluation Incomplete(EnvelopeRecording recording)
    {
        try { return recording.Evaluate(false); } catch (ArgumentException) { return new(new([]), [], false); }
    }
    public IReadOnlyList<TraceEvaluation> CloseOwner(string owner)
    {
        lock (_gate)
        {
            var keys = _recordings.Keys.Where(namedEntry => namedEntry.Owner == owner).ToArray();
            var results = keys.Where(namedEntry => !_recordings[namedEntry].Ended).Select(namedEntry => Incomplete(_recordings[namedEntry])).ToArray();
            foreach (var key in keys) _recordings.Remove(key);
            return results;
        }
    }
}
