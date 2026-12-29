using Testumgebung.Contracts;
using Testumgebung.Domain.Curves;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class AuraGradientTests
{
    [Fact]
    public void Irregular_samples_use_seconds_and_an_interpolated_window_boundary()
    {
        var wave = Raw([0, .01, .04, .1], [1, 3, 9, 21]);
        var gradient = Assert.IsType<Waveform>(AuraGradient.Calculate(wave, .025));
        Assert.Equal("V/s", gradient.Unit);
        Assert.Equal(new[] { .01, .04, .1 }, gradient.Times);
        Assert.All(gradient.Values, value => Assert.Equal(200, value, 9));
        Assert.Equal(new[] { 1d, 3, 9, 21 }, wave.Samples);
        Assert.Null(gradient.Quality);
        Assert.Null(gradient.SyncGroup);
        // A shorter window follows a recent change; a longer window smooths it.
        var nonlinear = Raw([0, .01, .02], [0, 0, 1]);
        Assert.Equal(100, AuraGradient.Calculate(nonlinear, .01)!.Values[^1], 9);
        Assert.Equal(50, AuraGradient.Calculate(nonlinear, .02)!.Values[^1], 9);
    }

    [Fact]
    public void Invalid_or_insufficient_data_is_not_a_zero_slope()
    {
        Assert.Null(AuraGradient.Calculate(Raw([0], [1]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0, 0], [1, 2]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([1, 0], [1, 2]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0, double.NaN], [1, 2]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0, 1], [1, double.PositiveInfinity]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0, 1], [-double.MaxValue, double.MaxValue]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0], [1, 2]), .01));
        Assert.Null(AuraGradient.Calculate(Raw([0, 1], [1, 2]), 0));
        Assert.Null(AuraGradient.Calculate(Raw([0, 1], [1, 2]), double.NaN));
        var regular = new Waveform("U", "V", 100, DateTimeOffset.UnixEpoch, new double[] { 1, 2, 3 });
        Assert.Equal(100, AuraGradient.Calculate(regular, .01)!.Values[0], 9);
        Assert.All(AuraGradient.Calculate(Raw([0, 1, 2], [4, 4, 4]), .5)!.Values, v => Assert.Equal(0, v));
    }

    [Fact]
    public void Display_uses_only_original_samples_and_excludes_evaluation_and_limits()
    {
        var plot = new WaveformPlotViewModel();
        var measurement = Raw([0, .01, .02], [0, 100, 2]);
        var metadata = new EnvelopeTraceMetadata("Grenze", "", "U", [0, .02], [], 0, 0, true);
        var assessed = measurement with { Quality = metadata.Encode() };
        var limit = measurement with { Channel = "U · Obergrenze", Quality = null };
        var slope = measurement with { Channel = "U (Steigung)", Unit = "V/s",
            Quality = (metadata with { Curve = "Steigung" }).Encode() };
        var trigger = measurement with { Channel = "U · Auswertungsstart", Quality = null };
        plot.SetData(new WaveformSet([assessed, limit, slope, trigger]));
        var owner = new object();
        Assert.Null(plot.AuraGradientPlot);
        plot.SetAuraGradientVisible(owner, true);
        var gradient = Assert.IsType<WaveformPlotViewModel>(plot.AuraGradientPlot);
        Assert.Single(gradient.Channels);
        plot.CursorTime = .02;
        Assert.Equal("100 V/s", gradient.Channels[0].CursorText);
        var raw = measurement with { Channel = "U · Messwert", Samples = [0, 1, 2] };
        plot.SetData(new WaveformSet([assessed, limit, slope, trigger, raw]));
        Assert.Single(gradient.Channels);
        Assert.Contains("Messwert", gradient.Channels[0].Id);
        plot.CursorTime = .02;
        Assert.Equal("100 V/s", gradient.Channels[0].CursorText);
        plot.SetAuraGradientVisible(owner, false);
        Assert.Null(plot.AuraGradientPlot);
    }

    [Fact]
    public void Zoom_and_cursor_sync_in_both_directions_and_survive_live_data_and_mode_changes()
    {
        var plot = new WaveformPlotViewModel();
        var owner = new object();
        var next = new object();
        var values = Enumerable.Range(0, 101).Select(i => i * .1).ToArray();
        plot.SetData([new PlotSource("U", "V", values)], 100, null);
        plot.SetAuraGradientVisible(owner, true);
        plot.SetAuraGradientVisible(next, true);
        var gradient = Assert.IsType<WaveformPlotViewModel>(plot.AuraGradientPlot);
        Assert.True(plot.CanOverlayAuraGradient);
        plot.CursorTime = 0;
        Assert.Equal("—", gradient.Channels[0].CursorText);
        plot.AuraGradientOverlay = true;
        Assert.True(plot.AuraGradientOverlay);
        plot.SetView(.1, .9);
        plot.CursorTime = .5;
        Assert.Equal(plot.ViewStart, gradient.ViewStart);
        Assert.Equal(plot.ViewEnd, gradient.ViewEnd);
        Assert.Equal(plot.CursorX, gradient.CursorX);
        Assert.Equal("10 V/s", gradient.Channels[0].CursorText);
        gradient.SetCursorAtX(250);
        Assert.Equal(gradient.CursorTime, plot.CursorTime);
        gradient.ZoomToX(250, 750);
        Assert.Equal(gradient.ViewStart, plot.ViewStart);
        Assert.Equal(gradient.ViewEnd, plot.ViewEnd);
        gradient.ClearCursorCommand.Execute(null);
        Assert.Null(plot.CursorTime);
        Assert.Null(gradient.CursorTime);
        plot.AuraWindowMs = 50;
        plot.AuraWindowMs = 123;
        Assert.Equal(50, plot.AuraWindowMs);
        plot.SetAuraGradientVisible(owner, false);
        Assert.Same(gradient, plot.AuraGradientPlot);
        plot.SetData([new PlotSource("U", "V", values)], 100, null, keepView: true);
        Assert.Same(gradient, plot.AuraGradientPlot);
        plot.SetAuraGradientVisible(next, false);
        Assert.False(plot.AuraGradientOverlay);
        Assert.Null(plot.AuraGradientPlot);
        plot.SetAuraGradientVisible(owner, true);
        Assert.False(plot.AuraGradientOverlay);
        plot.Clear();
        Assert.False(plot.HasAuraGradient);
        Assert.NotEmpty(plot.AuraGradientHint);
        Assert.Null(plot.AuraGradientPlot);
    }

    [Fact]
    public void True_trace_raw_values_remain_independent_of_authoritative_slope_and_rating()
    {
        var recordings = new EnvelopeRecordings();
        var now = DateTimeOffset.UnixEpoch;
        recordings.Start("owner", "trace", [new("U", "V", null)], now, maxGap: 2,
            slope: new(SlopeWindowMode.Consecutive, 2, -10, 10));
        recordings.Add("owner", "trace", 0, [0], now);
        recordings.Add("owner", "trace", .01, [1], now);
        recordings.Add("owner", "trace", .02, [2], now);
        var trace = recordings.Stop("owner", "trace");
        var raw = trace.Data.Recording!.RawChannels[0];
        var savedAssessment = trace.Data.Channels.Select(c => c.Quality).ToArray();
        var savedRating = trace.Passed;
        var plot = new WaveformPlotViewModel();
        plot.SetData(trace.Data);
        plot.SetAuraGradientVisible(this, true);
        plot.CursorTime = .02;
        Assert.Equal("100 V/s", Assert.Single(plot.AuraGradientPlot!.Channels).CursorText);
        Assert.Equal(new[] { 0d, 1, 2 }, raw.Samples);
        Assert.Equal(savedAssessment, trace.Data.Channels.Select(c => c.Quality).ToArray());
        Assert.Equal(savedRating, trace.Passed);
        plot.SetAuraGradientVisible(this, false);
        Assert.Null(plot.AuraGradientPlot);
    }

    [Fact]
    public void One_calculated_sample_per_channel_is_visible_at_its_real_timestamp()
    {
        var plot = new WaveformPlotViewModel();
        var first = Raw([0, .01], [0, 1]);
        var second = Raw([0, .02], [0, 2]) with { Channel = "U2" };
        plot.SetData(new WaveformSet([first, second]));
        plot.SetAuraGradientVisible(this, true);
        var gradient = plot.AuraGradientPlot!;
        Assert.Equal(2, gradient.SampleMarkers.Count);
        Assert.False(gradient.ShowContentFilters);
        plot.CursorTime = 0;
        Assert.All(gradient.Channels, c => Assert.Equal("—", c.CursorText));
    }

    [Fact]
    public void Different_units_keep_separate_axes_and_shared_time()
    {
        var plot = new WaveformPlotViewModel();
        var first = Raw([0, .01, .02, .03, .04, .05], [0, 1, 2, 3, 4, 5]);
        var second = first with { Channel = "I", Unit = "A", Samples = [0, 2, 4, 6, 8, 10] };
        plot.SetData(new WaveformSet([first, second]));
        plot.SetAuraGradientVisible(this, true);
        Assert.True(plot.HasPanes);
        var gradient = plot.AuraGradientPlot!;
        Assert.Equal(2, gradient.Panes.Count);
        Assert.False(plot.CanOverlayAuraGradient);
        plot.AuraGradientOverlay = true;
        Assert.False(plot.AuraGradientOverlay);
        gradient.Panes[1].CursorTime = .04;
        Assert.Equal(.04, plot.CursorTime);
        Assert.All(gradient.Panes, p => Assert.Equal(plot.CursorX, p.CursorX));
        Assert.Equal("200 A/s", gradient.Panes[1].Channels[0].CursorText);
        plot.SetAuraGradientVisible(this, false);
    }

    private static Waveform Raw(double[] times, double[] values) => new("U", "V", 0, DateTimeOffset.UnixEpoch, values, times);
}
