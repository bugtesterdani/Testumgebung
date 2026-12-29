using Testumgebung.Contracts;

namespace Testumgebung.Presentation.ViewModels;

public sealed partial class WaveformPlotViewModel
{
    private Func<IReadOnlyList<Waveform>>? _auraRaw;
    private readonly HashSet<object> _auraPresentations = [];
    private WaveformPlotViewModel? _auraGradient;
    private WaveformPlotViewModel? _auraAxisOwner;
    private int _auraWindowMs = 10;
    private bool _auraOverlay;
    private string _auraGradientHint = "";

    public WaveformPlotViewModel? AuraGradientPlot => _auraGradient;
    private bool IsAuraGradientDisplay => _auraAxisOwner is not null || _parent?._auraAxisOwner is not null;
    public bool HasAuraGradient => _auraGradient?.HasData == true;
    public IReadOnlyList<int> AuraWindowOptions { get; } = [1, 10, 50, 100, 500, 1000];
    public int AuraWindowMs
    {
        get => _auraWindowMs;
        set
        {
            if (!AuraWindowOptions.Contains(value) || !SetProperty(ref _auraWindowMs, value)) return;
            RefreshAuraGradient();
        }
    }

    public string AuraGradientHint => _auraGradientHint;
    public bool CanOverlayAuraGradient => HasAuraGradient && !HasPanes && _auraGradient?.HasPanes == false;
    public bool AuraGradientOverlay
    {
        get => _auraOverlay && CanOverlayAuraGradient;
        set
        {
            if (value && !CanOverlayAuraGradient) return;
            if (SetProperty(ref _auraOverlay, value)) OnPropertyChanged(nameof(AuraGradientSeparate));
        }
    }
    public bool AuraGradientSeparate => !AuraGradientOverlay;

    // Registration is confined to the visible Aura panel. In normal mode no derivative is
    // calculated, and closing/hiding the panel immediately releases its calculated samples.
    public void SetAuraGradientVisible(object owner, bool visible)
    {
        var wasVisible = _auraPresentations.Count > 0;
        if (visible) _auraPresentations.Add(owner);
        else _auraPresentations.Remove(owner);
        if (wasVisible == (_auraPresentations.Count > 0)) return;
        if (visible) RefreshAuraGradient();
        else
        {
            _auraGradient = null;
            _auraOverlay = false;
            NotifyAuraGradient();
        }
    }

    private void SetAuraRaw(Func<IReadOnlyList<Waveform>> factory)
    {
        _auraRaw = factory;
        RefreshAuraGradient();
    }

    private void RefreshAuraGradient()
    {
        if (_auraPresentations.Count == 0) return;
        var raw = _auraRaw?.Invoke() ?? [];
        var slopes = raw.Select(wave => AuraGradient.Calculate(wave, _auraWindowMs / 1000d))
            .OfType<Waveform>().ToArray();
        _auraGradientHint = slopes.Length == raw.Count && slopes.Length > 0
            ? "" : "Nicht für alle Kanäle sind gültige Rohwerte mit mindestens zwei Zeitpunkten verfügbar.";
        if (slopes.Length == 0) _auraGradient = null;
        else
        {
            _auraGradient ??= new WaveformPlotViewModel { _auraAxisOwner = this, ShowRms = false, TimeOrigin = TimeOrigin };
            _auraGradient.SetPresentationVisible(this, true);
            _auraGradient.SetData(new WaveformSet(slopes));
            SynchronizeAuraGradient();
        }
        NotifyAuraGradient();
    }

    private void NotifyAuraGradient()
    {
        if (!CanOverlayAuraGradient) _auraOverlay = false;
        OnPropertiesChanged(nameof(AuraGradientPlot), nameof(HasAuraGradient), nameof(AuraGradientHint),
            nameof(CanOverlayAuraGradient), nameof(AuraGradientOverlay), nameof(AuraGradientSeparate));
    }

    private void SynchronizeAuraGradient()
    {
        _auraGradient?.ApplySharedAxis(_viewStart, _viewEnd, _cursor);
    }

    private void ApplySharedAxis(double start, double end, double? cursor)
    {
        var rangeChanged = _viewStart != start || _viewEnd != end;
        var cursorChanged = _cursor != cursor;
        _viewStart = start;
        _viewEnd = end;
        _cursor = cursor;
        if (rangeChanged) Render();
        else if (cursorChanged) UpdateCursor();
        if (cursorChanged) ClearCursorCommand.RaiseCanExecuteChanged();
        foreach (var pane in Panes) pane.ApplySharedAxis(start, end, cursor);
    }

    private void AddAuraGradientSampleTimes(IReadOnlyList<Waveform> waves, Dictionary<string, double[]> samples)
    {
        if (!IsAuraGradientDisplay) return;
        foreach (var wave in waves) samples[wave.Channel] = wave.Times ?? [];
    }

    private static IReadOnlyList<Waveform> RawDisplayWaves(WaveformSet input, Waveform[] display,
        Dictionary<string, EnvelopeTraceMetadata?> metadata)
    {
        if (input.Recording is { } recording) return recording.RawChannels;
        return display.Where(wave => IsRawDisplayWave(wave, display, metadata[wave.Channel]))
            .Select(wave => AuraGradient.OriginalSamples(wave, metadata[wave.Channel])).ToArray();
    }

    private static bool IsRawDisplayWave(Waveform wave, Waveform[] display, EnvelopeTraceMetadata? metadata)
    {
        if (Classify(wave, metadata?.Curve == "Steigung" || wave.Channel.Contains("(Steigung)", StringComparison.Ordinal))
            != PlotContentKind.Measurement) return false;
        if (wave.Channel.EndsWith(" · Auswertungsstart", StringComparison.Ordinal) ||
            wave.Channel.EndsWith(" · Sicherheitsabbruch", StringComparison.Ordinal)) return false;
        return !display.Any(other => other.Channel == wave.Channel + " · Messwert");
    }

    private static IReadOnlyList<Waveform> RawPlotSources(IReadOnlyList<PlotSource> sources, double rate, IReadOnlyList<double>? times)
        => sources.Where(source => source.Kind == PlotContentKind.Measurement)
            .Select(source => new Waveform(source.Id, source.Unit, rate, DateTimeOffset.UnixEpoch, source.Samples, times?.ToArray())).ToArray();
}
