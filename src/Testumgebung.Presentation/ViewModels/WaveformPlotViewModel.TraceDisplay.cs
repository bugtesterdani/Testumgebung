using System.Collections.ObjectModel;
using Testumgebung.Contracts;
using Testumgebung.Domain.Curves;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class WaveformPlotViewModel
{
    private WaveformPlotViewModel? _parent;
    private bool _synchronizing, _hasTraceData;
    private bool _showMeasurements = true, _showSlopes = true, _showLimits = true, _showSafety = true, _showSuppressed = true;
    public ObservableCollection<WaveformPlotViewModel> Panes { get; } = [];
    public bool IsPane => _parent is not null;
    public bool HasPanes => Panes.Count > 0;
    public bool ShowContentFilters => !IsPane && _hasTraceData && !IsAuraGradientDisplay;
    public string PaneTitle { get; private set; } = "";
    public string ReplayWarning { get; private set; } = "";
    public string PartialWindowHint { get; private set; } = "";
    public bool HasPartialWindowHint => PartialWindowHint.Length > 0;
    public bool HasReplayWarning => ReplayWarning.Length > 0;
    public double PreferredHeight => HasPanes ? 500 : 230;
    public bool ShowMeasurements { get => _showMeasurements; set { if (SetProperty(ref _showMeasurements, value)) FilterChanged(); } }
    public bool ShowSlopes { get => _showSlopes; set { if (SetProperty(ref _showSlopes, value)) FilterChanged(); } }
    public bool ShowLimits { get => _showLimits; set { if (SetProperty(ref _showLimits, value)) FilterChanged(); } }
    public bool ShowSafety { get => _showSafety; set { if (SetProperty(ref _showSafety, value)) FilterChanged(); } }
    public bool ShowSuppressed { get => _showSuppressed; set { if (SetProperty(ref _showSuppressed, value)) FilterChanged(); } }

    private bool EffectiveVisible(PlotChannel channel)
    {
        if (!channel.IsVisible) return false;
        var source = _sources[channel.ColorIndex];
        return source.Kind switch
        {
            PlotContentKind.Measurement => ShowMeasurements,
            PlotContentKind.Slope => ShowSlopes,
            PlotContentKind.Limit => ShowLimits && (source.SlopeRelated ? ShowSlopes : ShowMeasurements),
            _ => ShowSafety && ShowMeasurements
        };
    }

    private void FilterChanged()
    {
        Render();
        foreach (var pane in Panes) { CopyFilters(pane); pane.Render(); }
    }
    private void CopyFilters(WaveformPlotViewModel pane)
    {
        pane._showMeasurements = ShowMeasurements; pane._showSlopes = ShowSlopes; pane._showLimits = ShowLimits;
        pane._showSafety = ShowSafety; pane._showSuppressed = ShowSuppressed;
    }
    private void SynchronizePanes(Action<WaveformPlotViewModel> update)
    {
        if (IsPane || _synchronizing) return;
        _synchronizing = true;
        try { foreach (var pane in Panes) update(pane); }
        finally { _synchronizing = false; }
    }

    private void ResetPanes() { if (!IsPane) Panes.Clear(); }

    internal Func<string?, EnvelopeTraceMetadata?> DecodeTraceMetadata { get; set; } = EnvelopeTraceMetadata.Decode;

    private void SetTraceData(WaveformSet input)
    {
        var metadata = input.Channels.ToDictionary(wave => wave.Channel, wave => DecodeTraceMetadata(wave.Quality));
        if (DeferData(() => ApplyTraceData(input, metadata), metadata.Values.Any(value => value?.Violations.Length > 0))) return;
        ApplyTraceData(input, metadata);
    }

    private void ApplyTraceData(WaveformSet input, Dictionary<string, EnvelopeTraceMetadata?> metadata)
    {
        var set = TraceRecordingSnapshot.ForDisplay(input);
        var waves = set.Channels.Where(wave => wave.Count > 0).ToArray();
        if (waves.Length == 0) { Clear(); return; }
        foreach (var wave in waves)
            if (!metadata.ContainsKey(wave.Channel)) metadata.Add(wave.Channel, DecodeTraceMetadata(wave.Quality));
        var times = CommonTimes(waves);
        var sources = waves.Select(wave => Resample(wave, times, metadata[wave.Channel])).ToArray();
        var groups = waves.GroupBy(wave => wave.Unit).ToArray();
        var reuse = groups.Length > 1 && Panes.Count == groups.Length &&
            Panes.Zip(groups).All(pair => pair.First.PaneTitle == pair.Second.Key &&
                pair.First.Channels.Select(channel => channel.Id).SequenceEqual(pair.Second.Select(wave => wave.Channel)));
        var remembered = reuse ? null : Panes.SelectMany(pane => pane.Channels).ToDictionary(channel => channel.Id, channel => channel.IsVisible);
        if (!reuse) ResetPanes();
        SetWaveChannels(waves, sources, times, metadata);
        if (!IsPane && groups.Length > 1) UpdatePanes(groups, sources, times, metadata, reuse, remembered);
        OnPropertiesChanged(nameof(HasPanes), nameof(PreferredHeight), nameof(ShowContentFilters), nameof(ReplayWarning), nameof(HasReplayWarning));
        SetAuraRaw(() => RawDisplayWaves(input, waves, metadata));
    }

    private void UpdatePanes(IGrouping<string, Waveform>[] groups, PlotSource[] sources, double[] times,
        Dictionary<string, EnvelopeTraceMetadata?> metadata, bool reuse, Dictionary<string, bool>? remembered)
    {
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index];
            var pane = reuse ? Panes[index] : new WaveformPlotViewModel { _parent = this, PaneTitle = group.Key, TimeOrigin = TimeOrigin, ShowRms = _auraAxisOwner is null };
            CopyFilters(pane);
            pane.SetWaveChannels(group.ToArray(), sources.Where(source => source.Unit == group.Key).ToArray(), times, metadata);
            if (!reuse)
            {
                foreach (var channel in pane.Channels)
                    if (remembered?.TryGetValue(channel.Id, out var visible) == true) channel.IsVisible = visible;
                Panes.Add(pane);
            }
        }
        SynchronizePanes(pane => { pane.SetView(ViewStart, ViewEnd); pane.CursorTime = CursorTime; });
    }

    private void SetWaveChannels(IReadOnlyList<Waveform> waves, IReadOnlyList<PlotSource> sources, double[] times,
        Dictionary<string, EnvelopeTraceMetadata?> allMetadata)
    {
        var metadata = waves.ToDictionary(wave => wave.Channel, wave => allMetadata[wave.Channel]);
        var violations = metadata.ToDictionary(pair => pair.Key, pair => pair.Value?.Violations ?? []);
        var samples = metadata.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value!.OriginalTimes);
        foreach (var raw in waves.Where(wave => wave.Channel.EndsWith(" · Messwert", StringComparison.Ordinal)
            && !metadata.Any(pair => pair.Key == wave.Channel[..^11] && pair.Value is { Curve: not "Steigung" })))
            samples[raw.Channel] = Enumerable.Range(0, raw.Count).Select(raw.TimeOf).ToArray();
        foreach (var marker in waves.Where(wave => wave.Channel.EndsWith(" · Auswertungsstart", StringComparison.Ordinal)))
            samples[marker.Channel] = [marker.TimeOf(0)];
        AddAuraGradientSampleTimes(waves, samples);
        var suppressed = metadata.SelectMany(pair => (pair.Value?.SuppressedSlopes ?? []).Select(sample => new SuppressedSlopeRow(pair.Key, sample))).ToArray();
        _hasTraceData = metadata.Values.Any(value => value is not null) || samples.Count > 0;
        ReplayWarning = string.Join(" ", waves.Select(wave => wave.DisplayWarning).Where(warning => !string.IsNullOrWhiteSpace(warning)).Distinct());
        ApplyPlotData(sources, 0, times, true, violations, samples.Count > 0, samples, suppressed);
        PartialWindowHint = string.Join("; ", metadata.SelectMany(pair => (pair.Value?.PartialWindowTimes ?? [])
            .Select(time => $"{pair.Key}: verkürztes Steigungs-Restfenster bei t={time:G6} s")));
        OnPropertiesChanged(nameof(PartialWindowHint), nameof(HasPartialWindowHint));
    }

    private static double[] CommonTimes(IReadOnlyList<Waveform> waves)
    {
        var first = Axis(waves[0]);
        if (waves.Skip(1).All(wave => SameAxis(waves[0], wave))) return first;
        foreach (var wave in waves.Skip(1))
            if (!SameAxis(waves[0], wave)) first = MergeTimes(first, Axis(wave));
        return first;
    }

    private static bool SameAxis(Waveform first, Waveform other)
    {
        if (first.Count != other.Count) return false;
        if (first.TimeValues is null && other.TimeValues is null) return first.SampleRate == other.SampleRate;
        for (var i = 0; i < first.Count; i++) if (first.TimeOf(i) != other.TimeOf(i)) return false;
        return true;
    }

    private static double[] Axis(Waveform wave)
    {
        var times = Enumerable.Range(0, wave.Count).Select(wave.TimeOf).ToArray();
        for (var i = 1; i < times.Length; i++)
            if (times[i - 1] >= times[i]) return times.Distinct().Order().ToArray(); // legacy unsorted/duplicate timestamps
        return times;
    }

    private static double[] MergeTimes(double[] left, double[] right)
    {
        var merged = new double[left.Length + right.Length];
        int i = 0, j = 0, count = 0;
        while (i < left.Length && j < right.Length)
        {
            if (left[i] < right[j]) merged[count++] = left[i++];
            else if (right[j] < left[i]) merged[count++] = right[j++];
            else { merged[count++] = left[i++]; j++; }
        }
        Array.Copy(left, i, merged, count, left.Length - i); count += left.Length - i;
        Array.Copy(right, j, merged, count, right.Length - j); count += right.Length - j;
        return merged[..count];
    }

    private static PlotSource Resample(Waveform wave, double[] times, EnvelopeTraceMetadata? metadata)
    {
        var values = new double[times.Length];
        var index = 0;
        for (var target = 0; target < times.Length; target++)
        {
            var time = times[target];
            while (index + 1 < wave.Count && wave.TimeOf(index + 1) < time) index++;
            if (time <= wave.TimeOf(0)) values[target] = wave.Values[0];
            else if (index + 1 >= wave.Count) values[target] = wave.Values[^1];
            else
            {
                var weight = Math.Clamp((time - wave.TimeOf(index)) / (wave.TimeOf(index + 1) - wave.TimeOf(index)), 0, 1);
                values[target] = wave.Values[index] * (1 - weight) + wave.Values[index + 1] * weight;
            }
        }
        var slope = metadata?.Curve == "Steigung" || wave.Channel.Contains("(Steigung)", StringComparison.Ordinal);
        return new(wave.Channel, wave.Unit, values)
        {
            Kind = Classify(wave, slope), SlopeRelated = slope, FirstTime = wave.TimeOf(0), LastTime = wave.TimeOf(wave.Count - 1)
        };
    }
    private static PlotContentKind Classify(Waveform wave, bool slope)
    {
        if (wave.Channel.Contains(" · Sicherheit", StringComparison.Ordinal) || wave.Channel.Contains(" · Abbruch", StringComparison.Ordinal)) return PlotContentKind.Safety;
        if (wave.Channel.Contains(" · Untergrenze", StringComparison.Ordinal) || wave.Channel.Contains(" · Obergrenze", StringComparison.Ordinal)
            || wave.Channel.Contains(" · Zielband", StringComparison.Ordinal)) return PlotContentKind.Limit;
        return slope ? PlotContentKind.Slope : PlotContentKind.Measurement;
    }

    private static bool WithinSource(PlotSource source, double time)
        => (source.FirstTime is null || time >= source.FirstTime) && (source.LastTime is null || time <= source.LastTime);

    private void UpdateSuppressionMarkers()
    {
        if (!ShowSuppressed || !ShowSlopes || _viewEnd <= _viewStart) return;
        var visible = Channels.Where(EffectiveVisible).Select(channel => channel.Id).ToHashSet();
        foreach (var row in _suppressedSlopes.Where(row => visible.Contains(row.Channel)
            && double.IsFinite(row.Sample.Time) && double.IsFinite(row.Sample.Slope)
            && row.Sample.Time >= _viewStart && row.Sample.Time <= _viewEnd).Take(1000))
        {
            var sample = row.Sample;
            SuppressionMarkers.Add(new((sample.Time - _viewStart) / (_viewEnd - _viewStart) * PlotWidth, Y(sample.Slope), row.Description));
        }
    }
}
