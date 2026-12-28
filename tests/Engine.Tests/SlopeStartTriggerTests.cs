using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.Domain.Curves;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class SlopeStartTriggerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static EnvelopeRecordings Start(SlopeWindowMode mode = SlopeWindowMode.Consecutive, int points = 2,
        double? duration = null, int minimumPoints = 2, double? safetyMaximum = null, double? stopAbsolute = null, TraceTargetBand? target = null)
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "trace", [new("U", "V", null) { SlopeStartMinimum = 5, SafetyMaximum = safetyMaximum }],
            Now, maxGap: 10, duration: duration, slope: new(mode, points, -1.5, 1.5),
            minimumPoints: minimumPoints, stopAbsolute: stopAbsolute, target: target);
        return recordings;
    }

    private static TraceEvaluation Capture(EnvelopeRecordings recordings, params double[] samples)
    {
        for (var index = 0; index < samples.Length; index++) recordings.Add("owner", "trace", index, [samples[index]], Now);
        return recordings.Stop("owner", "trace");
    }

    [Theory]
    [InlineData(SlopeWindowMode.Consecutive, 2)]
    [InlineData(SlopeWindowMode.Rolling, 3)]
    [InlineData(SlopeWindowMode.Disjoint, 3)]
    public void Crossing_is_baseline_later_peak_is_fail_and_raw_preserved(SlopeWindowMode mode, int points)
    {
        var trace = Capture(Start(mode, points), 0, 0.1, 0.1, 5, 5, 5, 5, 5, 11);
        Assert.True(trace.Complete);
        Assert.False(trace.Passed);
        var assessment = Assert.Single(trace.Channels);
        Assert.Equal(3d, assessment.EvaluationStartTime);
        Assert.Single(assessment.Details);
        Assert.Equal(8d, assessment.Details[0].Time);
        Assert.True(assessment.Details[0].Value >= 3);
        Assert.All(assessment.OriginalTimes, time => Assert.True(time > 3));
        var recording = trace.Data.Recording!;
        Assert.Equal(9, Assert.Single(recording.RawChannels).Count);
        var snapshot = TraceRecordingSnapshot.Parse(recording.Snapshot);
        Assert.Equal(TraceRecordingSnapshot.TriggerAlgorithmVersion, snapshot.AlgorithmVersion);
        Assert.Equal(5d, snapshot.Channels[0].SlopeStartMinimum);
        var plotted = snapshot.Reconstruct(recording.RawChannels);
        Assert.All(plotted.Channels, wave => Assert.Null(wave.DisplayWarning));
        var marker = Assert.Single(plotted.Channels, wave => wave.Channel == "U · Auswertungsstart");
        Assert.Equal(3d, marker.TimeOf(0));
        Assert.Equal(5d, marker.Values[0]);
        Assert.Contains(plotted.Channels, wave => wave.Channel == "U · Messwert" && wave.Count == 9);
        var plot = new WaveformPlotViewModel();
        plot.SetData(trace.Data);
        Assert.Contains(plot.Channels, channel => channel.Id == marker.Channel);
    }

    [Fact]
    public void Threshold_latches_even_if_signal_falls_below_again()
    {
        var trace = Capture(Start(), 0, 5, 4, 0);
        Assert.False(trace.Passed);
        Assert.Equal(new double[] { -1, -4 }, trace.Data.Channels[0].Samples);
        Assert.Equal(3d, Assert.Single(trace.Channels[0].Violations));
        Assert.True(Capture(Start(), 0, 5, 6, 6).Passed);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, 5)]
    public void Never_reached_or_only_baseline_is_incomplete(double a, double b, double c)
    {
        var trace = Capture(Start(), a, b, c);
        Assert.False(trace.Complete);
        Assert.False(trace.Passed);
        Assert.NotNull(trace.IncompleteReason);
        Assert.Equal(3, Assert.Single(trace.Data.Recording!.RawChannels).Count);
    }

    [Fact]
    public void Minimum_points_counts_only_evaluation_samples()
    {
        var trace = Capture(Start(minimumPoints: 3), 0, 0, 0, 5, 6);
        Assert.False(trace.Complete);
        Assert.Contains("mindestens 3", trace.IncompleteReason);
    }

    [Fact]
    public void Channel_starts_and_windows_are_independent_and_duration_begins_at_last_start()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "trace",
            [new("U", "V", null) { SlopeStartMinimum = 5 }, new("I", "A", null) { SlopeStartMinimum = 2 }, new("T", "K", null)],
            Now, maxGap: 10, duration: 2, slope: new(SlopeWindowMode.Disjoint, 2, -1.5, 1.5));
        double[][] samples = [[0, 0, 0], [5, 0, 1], [6, 0, 2], [6, 2, 3], [6, 2, 4], [6, 3, 5]];
        for (var index = 0; index < samples.Length; index++)
        {
            recordings.Add("owner", "trace", index, samples[index], Now);
            Assert.Equal(index >= 3 ? 5d : (double?)null, recordings.EndTime("owner", "trace"));
            Assert.Equal(index == 5, recordings.IsEnded("owner", "trace"));
        }
        var trace = recordings.Stop("owner", "trace");
        Assert.True(trace.Passed);
        Assert.Equal(new double[] { 2, 4, 5 }, trace.Channels[0].OriginalTimes);
        Assert.Equal(new double[] { 4, 5 }, trace.Channels[1].OriginalTimes);
        Assert.Equal(new double[] { 1, 3, 5 }, trace.Channels[2].OriginalTimes);
        Assert.Equal(1d, trace.Channels[0].EvaluationStartTime);
        Assert.Equal(3d, trace.Channels[1].EvaluationStartTime);
        Assert.Null(trace.Channels[2].EvaluationStartTime);
        var source = trace.Data.Recording!;
        var replay = TraceRecordingSnapshot.Parse(source.Snapshot).Reconstruct(source.RawChannels);
        Assert.All(replay.Channels, wave => Assert.Null(wave.DisplayWarning));
    }

    [Fact]
    public void Safety_limit_is_checked_before_trigger_and_saved_with_raw_data()
    {
        var recordings = Start(safetyMaximum: 4);
        recordings.Add("owner", "trace", 0, [0], Now);
        var preview = recordings.Add("owner", "trace", 1, [5], Now)!;
        Assert.True(preview.Finished);
        Assert.True(preview.EarlyStop!.HardLimit);
        var final = recordings.Stop("owner", "trace");
        Assert.False(final.Passed);
        Assert.Null(final.Channels[0].EvaluationStartTime);
        Assert.Equal(new double[] { 0, 5 }, final.Data.Recording!.RawChannels[0].Samples);
    }

    [Fact]
    public void Slope_abort_works_after_trigger_and_target_cannot_end_before_it()
    {
        var recordings = Start(stopAbsolute: 0, target: new TraceTargetBand(0, 1, 2));
        recordings.Add("owner", "trace", 0, [0], Now);
        recordings.Add("owner", "trace", 1, [0], Now);
        Assert.False(recordings.IsEnded("owner", "trace"));
        recordings.Add("owner", "trace", 2, [5], Now);
        Assert.False(recordings.IsEnded("owner", "trace"));
        var result = recordings.Add("owner", "trace", 3, [9], Now)!;
        Assert.True(result.Finished);
        Assert.False(result.EarlyStop!.HardLimit);
        Assert.Equal(4d, result.EarlyStop.Value);
    }

    [Fact]
    public void Store_and_restore_the_assessment_without_reclassifying_start_jump()
    {
        var trace = Capture(Start(), 0, 0, 5, 6);
        var run = new ResultRun { RunId = "trigger", Started = Now, Ended = Now.AddSeconds(3), Rating = ResultRating.Pass };
        for (var index = 0; index < trace.Data.Channels.Count; index++)
            run.Waveforms.Add(new("wave" + index, 1, "trace", trace.Data.Channels[index]) { Recording = index == 0 ? trace.Data.Recording : null });
        var restored = ResultFile.Read(ResultFile.ToBytes(run));
        Assert.Empty(restored.Problems);
        Assert.Contains(restored.Run.Waveforms, wave => wave.Data.Channel == "U · Auswertungsstart" && wave.Data.TimeOf(0) == 2);
        Assert.All(restored.Run.Waveforms, wave => Assert.Null(wave.Data.DisplayWarning));
        var assessment = EnvelopeTraceMetadata.Decode(restored.Run.Waveforms.Single(wave => wave.Data.Channel == "U").Data.Quality)!;
        Assert.True(assessment.Complete);
        Assert.Empty(assessment.Details);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("bad")]
    [InlineData("1;2")]
    public void Invalid_start_values_are_configuration_errors(string value)
    {
        var step = NewBlock(value);
        Assert.NotEmpty(BlockCatalog.Default.Rebuild(step));
    }

    [Theory]
    [InlineData(TraceBlocks.Start, "  ")]
    [InlineData(TraceBlocks.Start, ";")]
    [InlineData(TraceBlocks.Start, " ; ")]
    [InlineData(TraceBlocks.Record, "  ")]
    [InlineData(TraceBlocks.Record, ";")]
    [InlineData(TraceBlocks.Record, " ; ")]
    public void Inactive_start_input_roundtrips_verbatim_without_requiring_new_format(string blockType, string input)
    {
        var step = BlockCatalog.Default.Create(blockType, "start", parameters: new Dictionary<string, string>
        {
            [TraceBlocks.EvaluationParameter] = TraceBlocks.PairSlope,
            [TraceBlocks.SlopeStartParameter] = input,
        });
        var serializer = new ProjectSerializer();
        var project = new TestProject(Test(Group("loop").Add(step)));
        var json = serializer.Serialize(project);
        Assert.False(TraceBlocks.UsesSlopeStart(step));
        Assert.Equal(1, (int)JsonNode.Parse(json)!["formatVersion"]!);
        var copy = serializer.Deserialize(json);
        var copied = Assert.IsType<StepDefinition>(copy.Definition.Find("start"));
        Assert.Equal(input, copied.Parameters[TraceBlocks.SlopeStartParameter]);
        Assert.False(TraceBlocks.UsesSlopeStart(copied));
        Assert.Equal(json, serializer.Serialize(copy));
    }

    [Fact]
    public void Trigger_format_version_guards_old_executors_and_table_keeps_associations()
    {
        var step = NewBlock("5");
        var serializer = new ProjectSerializer();
        var project = new TestProject(Test(Group("loop").Add(step)));
        var json = serializer.Serialize(project);
        Assert.Equal(2, (int)JsonNode.Parse(json)!["formatVersion"]!);
        var oldHeader = JsonNode.Parse(json)!;
        oldHeader["formatVersion"] = 1;
        Assert.Throws<ProjectFormatException>(() => serializer.Deserialize(oldHeader.ToJsonString()));
        var cloned = serializer.Deserialize(json);
        Assert.Equal("5", ((StepDefinition)cloned.Definition.Find("start")!).Parameters[TraceBlocks.SlopeStartParameter]);
        var editor = new EditorViewModel(cloned);
        editor.SelectedNode = editor.FindNode("start");
        var properties = Assert.IsType<StepPropertiesViewModel>(editor.Properties);
        var field = properties.Parameters.Single(row => row.Descriptor.Name == "Kanaele");
        properties.ApplyTableValues(ParameterTable.Write(field, [new string?[] { "A", "V", "", "", "5,5" }, new string?[] { "B", "A", "", "", null }]));
        var rows = ParameterTable.Read(field).Rows;
        Assert.Equal("5.5", rows[0][4]);
        Assert.Equal("", rows[1][4]);
        properties.ApplyTableValues(ParameterTable.Write(field, rows.Reverse().ToArray()));
        Assert.Equal(";5.5", properties.Step.Parameters[TraceBlocks.SlopeStartParameter]);
        Assert.Empty(properties.Diagnostics);
        properties.ApplyTableValues(ParameterTable.Write(field, [new string?[] { "A", "V", "", "", null }]));
        Assert.Equal(1, (int)JsonNode.Parse(serializer.Serialize(cloned))!["formatVersion"]!);
    }

    [Fact]
    public void Triggered_target_requires_valid_windows_and_minimum_duration()
    {
        var recordings = Start(mode: SlopeWindowMode.Rolling, points: 3, target: new TraceTargetBand(5, 6, 2));
        recordings.Add("owner", "trace", 0, [0], Now);
        recordings.Add("owner", "trace", 1, [5], Now);
        recordings.Add("owner", "trace", 2, [5], Now);
        Assert.False(recordings.IsEnded("owner", "trace"));
        var result = recordings.Add("owner", "trace", 3, [5], Now)!;
        Assert.True(result.TargetReached);
        Assert.True(result.Passed);
    }

    [Fact]
    public void Trigger_window_uses_its_own_initial_exception_clock()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "trace", [new("U", "V", null) { SlopeStartMinimum = 5 }],
            Now, maxGap: 10, slope: new(SlopeWindowMode.Consecutive, 2, -1.5, 1.5)
            { InitialExceptionCount = 1, InitialExceptionWindow = 1 });
        recordings.Add("owner", "trace", 0, [0], Now);
        recordings.Add("owner", "trace", 10, [5], Now);
        recordings.Add("owner", "trace", 11, [9], Now);
        recordings.Add("owner", "trace", 12, [9], Now);
        var result = recordings.Stop("owner", "trace");
        Assert.True(result.Passed);
        Assert.Equal(11d, Assert.Single(result.Channels[0].SuppressedSlopes).Time);
    }

    [Fact]
    public void Domain_rejects_nonfinite_start_values_and_nonslope_trigger()
    {
        var recordings = new EnvelopeRecordings();
        Assert.Throws<ArgumentException>(() => recordings.Start("owner", "trace",
            [new("U", "V", null) { SlopeStartMinimum = double.NaN }], Now,
            slope: new(SlopeWindowMode.Consecutive, 2, -1.5, 1.5)));
        Assert.Throws<ArgumentException>(() => recordings.Start("owner", "trace",
            [new("U", "V", null) { SlopeStartMinimum = 5 }], Now));
    }

    [Fact]
    public void Missing_trigger_respects_point_limit_and_retains_raw_samples_on_error()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "trace", [new("U", "V", null) { SlopeStartMinimum = 5 }],
            Now, maxPoints: 2, slope: new(SlopeWindowMode.Consecutive, 2, -1.5, 1.5));
        recordings.Add("owner", "trace", 0, [0], Now);
        recordings.Add("owner", "trace", 1, [0], Now);
        Assert.Throws<InvalidOperationException>(() => recordings.Add("owner", "trace", 2, [0], Now));
        var trace = recordings.Stop("owner", "trace");
        Assert.False(trace.Complete);
        Assert.False(trace.Passed);
        Assert.Equal(2, trace.Data.Recording!.RawChannels[0].Count);
    }

    private static StepDefinition NewBlock(string start) => BlockCatalog.Default.Create(TraceBlocks.Start, "start", parameters:
        new Dictionary<string, string> { [TraceBlocks.EvaluationParameter] = TraceBlocks.PairSlope, ["SteigungMin"] = "-1.5",
            ["SteigungMax"] = "1.5", [TraceBlocks.SlopeStartParameter] = start });
}
