using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class WaveformRenderingPerformanceTests
{
    private static WaveformSet Data(int count, double offset = 0, bool extra = false)
    {
        var times = Enumerable.Range(0, count).Select(i => i / 1000d).ToArray();
        var values = times.Select(t => 5 * (1 - Math.Exp(-t)) + offset).ToArray();
        var quality = new EnvelopeTraceMetadata("band", "hash", "U", times, [], 0, 0, false).Encode();
        var waves = new List<Waveform>
        {
            new("U", "V", 1000, DateTimeOffset.UnixEpoch, values, times, quality),
            new("U · Untergrenze", "V", 1000, DateTimeOffset.UnixEpoch, new double[count], times),
            new("U · Obergrenze", "V", 1000, DateTimeOffset.UnixEpoch, Enumerable.Repeat(6d, count).ToArray(), times),
            new("U (Steigung)", "V/s", 1000, DateTimeOffset.UnixEpoch, values, times, quality),
            new("U · Sicherheit", "V", 1000, DateTimeOffset.UnixEpoch, Enumerable.Repeat(7d, count).ToArray(), times)
        };
        if (extra) waves.Add(new("I", "A", 1000, DateTimeOffset.UnixEpoch, values, times));
        return new(waves);
    }

    [Fact]
    public void Same_structure_retains_panes_channels_and_series_and_decodes_once()
    {
        var plot = new WaveformPlotViewModel();
        var decodes = 0;
        Func<string?, EnvelopeTraceMetadata?> decoder = quality => { decodes++; return EnvelopeTraceMetadata.Decode(quality); };
        typeof(WaveformPlotViewModel).GetProperty("DecodeTraceMetadata", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(plot, decoder);
        plot.SetData(Data(4000));
        Assert.Equal(5, decodes);
        var panes = plot.Panes.ToArray();
        var rootChannels = plot.Channels.ToArray();
        var channels = panes[0].Channels.ToArray();
        var series = panes[0].Series.ToArray();
        plot.SetView(0.1, 0.2);
        plot.CursorTime = 0.15;
        plot.SetData(Data(4000, 0.1));
        Assert.Equal(10, decodes);
        Assert.Equal(panes, plot.Panes.ToArray());
        Assert.All(rootChannels.Zip(plot.Channels), pair => Assert.Same(pair.First, pair.Second));
        Assert.All(channels.Zip(panes[0].Channels), pair => Assert.Same(pair.First, pair.Second));
        Assert.All(series.Zip(panes[0].Series), pair => Assert.Same(pair.First, pair.Second));
        Assert.Equal(0.1, plot.ViewStart);
        Assert.Equal(0.2, plot.ViewEnd);
        Assert.Equal(0.15, plot.CursorTime);
        panes[0].Channels[0].IsVisible = false;
        plot.SetData(Data(4000, 0.2));
        Assert.False(panes[0].Channels[0].IsVisible);
        plot.SetData(Data(4000, extra: true));
        Assert.Equal(3, plot.Panes.Count);
        Assert.NotSame(panes[0], plot.Panes[0]);
    }

    [Fact]
    public void Dense_points_are_hidden_and_zoom_recovers_actual_markers()
    {
        var plot = new WaveformPlotViewModel();
        plot.SetData(Data(100));
        Assert.Equal(100, plot.Panes[0].SampleMarkers.Count);
        Assert.Equal(0, plot.Panes[0].SampleMarkers[0].X);
        Assert.Equal(1000, plot.Panes[0].SampleMarkers[^1].X, 6);
        plot.SetData(Data(4000));
        Assert.All(plot.Panes, pane => Assert.Empty(pane.SampleMarkers));
        plot.SetView(0, 0.099);
        Assert.Equal(100, plot.Panes[0].SampleMarkers.Count);
        Assert.Equal(1000, plot.Panes[0].SampleMarkers[^1].X, 6);
    }

    [Fact]
    public void Multiple_visible_bindings_and_hidden_updates_use_only_latest_snapshot()
    {
        var plot = new WaveformPlotViewModel();
        var first = new object(); var second = new object();
        plot.SetPresentationVisible(first, true);
        plot.SetPresentationVisible(second, true);
        plot.SetData(Data(100));
        var revision = plot.RenderVersion;
        plot.SetPresentationVisible(first, false);
        plot.SetData(Data(200));
        Assert.True(plot.RenderVersion > revision);
        plot.SetPresentationVisible(second, false);
        revision = plot.RenderVersion;
        var violating = Data(300);
        var wave = violating.Channels[0] with { Quality = new EnvelopeTraceMetadata("band", "hash", "U", [0], [0], 1, 1, false).Encode() };
        plot.SetData(new WaveformSet([wave]));
        Assert.True(plot.HasEnvelopeViolation);
        plot.SetData(Data(4000));
        Assert.False(plot.HasEnvelopeViolation);
        Assert.Equal(revision, plot.RenderVersion);
        plot.SetPresentationVisible(first, true);
        Assert.Equal(revision + 1, plot.RenderVersion);
        Assert.Equal(4000, plot.Count);
    }

    [Fact]
    public void Replacing_plain_curve_data_reuses_channels_and_lines_and_resets_visibility()
    {
        var plot = new WaveformPlotViewModel();
        plot.SetData([new PlotSource("U", "V", [0d, 1d])], 1, null);
        var channel = Assert.Single(plot.Channels);
        var series = Assert.Single(plot.Series);
        plot.SetData([new PlotSource("U", "V", [1d, 2d])], 1, null);
        Assert.Same(channel, Assert.Single(plot.Channels));
        Assert.Same(series, Assert.Single(plot.Series));
        channel.IsVisible = false;
        plot.SetData([new PlotSource("U", "V", [2d, 3d])], 1, null);
        Assert.Same(channel, Assert.Single(plot.Channels));
        Assert.True(channel.IsVisible);
    }

    [Fact]
    public void Different_time_axes_are_merged_without_duplicate_points()
    {
        var plot = new WaveformPlotViewModel();
        plot.SetData(new WaveformSet([
            new Waveform("A", "V", 1, DateTimeOffset.UnixEpoch, [0d, 2d], [0d, 2d]),
            new Waveform("B", "V", 1, DateTimeOffset.UnixEpoch, [1d, 2d, 3d], [1d, 2d, 3d])]));
        Assert.Equal(4, plot.Count);
        Assert.Equal(2, plot.Series.Count);
        plot.CursorTime = 2;
        Assert.All(plot.Channels, channel => Assert.Equal("2 V", channel.CursorText));
    }

    [Fact]
    public void Benchmark_4000_points_two_units_reports_median_and_reuses_all_objects()
    {
        var plot = new WaveformPlotViewModel();
        var data = Data(4000);
        plot.SetData(data);
        var panes = plot.Panes.ToArray();
        var channels = plot.Channels.ToArray();
        var series = plot.Series.ToArray();
        var samples = new List<double>();
        for (var i = 0; i < 15; i++)
        {
            var watch = Stopwatch.StartNew();
            plot.SetData(data);
            watch.Stop();
            samples.Add(watch.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        Console.WriteLine($"D2 4000 points, 5 channels, 2 units: median {samples[samples.Count / 2]:F2} ms; max {samples[^1]:F2} ms; new panes/channels/series: 0");
        Assert.All(panes.Zip(plot.Panes), pair => Assert.Same(pair.First, pair.Second));
        Assert.All(channels.Zip(plot.Channels), pair => Assert.Same(pair.First, pair.Second));
        Assert.All(series.Zip(plot.Series), pair => Assert.Same(pair.First, pair.Second));
    }
}
