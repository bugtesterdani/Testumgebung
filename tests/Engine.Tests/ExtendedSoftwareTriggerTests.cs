using System.Text.Json.Nodes;
using Testumgebung.Contracts;
using Testumgebung.DatabaseAdapters;
using Testumgebung.Domain.Curves;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class ExtendedSoftwareTriggerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly SlopeLimits Limits = new(SlopeWindowMode.Consecutive, 2, -1.5, 1.5);

    [Theory]
    [InlineData(false, 0, 5, 6, 10)]
    [InlineData(true, 10, 5, 4, 0)]
    public void Shared_trigger_starts_every_channel_and_preserves_a_later_peak(bool falling, double before, double crossing, double after, double peak)
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null) { SlopeStartMinimum = 5, SlopeStartFalling = falling, SharedSlopeTrigger = true },
            new("I", "A", null)], Now, maxGap: 10, slope: Limits);
        var values = new[] { before, crossing, after, peak };
        for (var index = 0; index < values.Length; index++) recordings.Add("owner", "curve", index, [values[index], index == 0 ? 99 : 1], Now);
        var result = recordings.Stop("owner", "curve");
        Assert.True(result.Complete);
        Assert.False(result.Passed);
        Assert.All(result.Channels, channel => Assert.Equal(1d, channel.EvaluationStartTime));
        Assert.Single(result.Channels[0].Details);
        Assert.Empty(result.Channels[1].Details);
        var snapshot = TraceRecordingSnapshot.Parse(result.Data.Recording!.Snapshot);
        Assert.Equal(TraceRecordingSnapshot.ExtendedTriggerAlgorithmVersion, snapshot.AlgorithmVersion);
        Assert.All(snapshot.Reconstruct(result.Data.Recording.RawChannels).Channels, channel => Assert.Null(channel.DisplayWarning));
    }

    [Fact]
    public void Hysteresis_requires_arming_and_each_channel_can_have_a_different_direction()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null) { SlopeStartMinimum = 5, SlopeStartHysteresis = 1 },
            new("I", "A", null) { SlopeStartMinimum = 5, SlopeStartFalling = true, SlopeStartHysteresis = 1 }], Now,
            maxGap: 10, slope: new(SlopeWindowMode.Consecutive, 2, -10, 10));
        double[][] samples = [[5, 5], [4.5, 5.5], [5, 5], [4, 5.5], [5, 6], [6, 5], [6, 4]];
        for (var index = 0; index < samples.Length; index++) recordings.Add("owner", "curve", index, samples[index], Now);
        var result = recordings.Stop("owner", "curve");
        Assert.True(result.Passed);
        Assert.Equal(4d, result.Channels[0].EvaluationStartTime);
        Assert.Equal(5d, result.Channels[1].EvaluationStartTime);
    }

    [Fact]
    public void Shared_trigger_uses_first_sample_not_before_trigger_receipt_for_each_channel_and_roundtrips()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null) { SlopeStartMinimum = 5, SharedSlopeTrigger = true },
            new("I", "A", null)], Now, maxGap: 10, slope: Limits, independentTimes: true);
        Add([0, 99], [0.25, 0.125]);
        Add([5, 99], [1.25, 1.125]);
        Add([6, 1], [2.25, 2.125]);
        Add([7, 2], [3.25, 3.125]);
        var result = recordings.Stop("owner", "curve");
        Assert.True(result.Passed);
        Assert.Equal(1.25, result.Channels[0].EvaluationStartTime);
        Assert.Equal(2.125, result.Channels[1].EvaluationStartTime);
        Assert.Equal(1, result.Data.Channels.Single(wave => wave.Channel == "I").Values[0], 10);
        var raw = result.Data.Recording!;
        Assert.Equal(TraceRecordingSnapshot.IndependentTimeAlgorithmVersion, TraceRecordingSnapshot.Parse(raw.Snapshot).AlgorithmVersion);
        var run = new ResultRun { RunId = "independent-time", Started = Now, Ended = Now.AddSeconds(4), Rating = ResultRating.Pass };
        for (var index = 0; index < result.Data.Channels.Count; index++)
            run.Waveforms.Add(new("wave" + index, 1, "curve", result.Data.Channels[index]) { Recording = index == 0 ? raw : null });
        var stored = TraceResultStorage.Collapse(run.Waveforms);
        Assert.All(stored, wave => Assert.NotNull(wave.Data.TimeValues));
        Assert.StartsWith(TraceResultStorage.IndependentPrefix, stored[0].Data.Quality);
        var reopened = ResultFile.Read(ResultFile.ToBytes(run));
        Assert.Empty(reopened.Problems);
        Assert.All(reopened.Run.Waveforms, wave => Assert.Null(wave.Data.DisplayWarning));
        Assert.Equal(new[] { 0.25, 1.25, 2.25, 3.25 }, reopened.Run.Waveforms.Single(wave => wave.Data.Channel == "U · Messwert").Data.Times);
        Assert.Equal(new[] { 0.125, 1.125, 2.125, 3.125 }, reopened.Run.Waveforms.Single(wave => wave.Data.Channel == "I · Messwert").Data.Times);
        return;

        void Add(double[] values, double[] times) => recordings.AddMeasuredTimes("owner", "curve", values,
            times.Select(Now.AddSeconds).ToArray(), Now.AddSeconds(times.Max()));
    }

    [SqliteFact]
    public async Task Sql_storage_roundtrips_independent_time_axes_and_frozen_assessment()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null), new("I", "A", null)], Now,
            maxGap: 10, slope: Limits, independentTimes: true);
        recordings.AddMeasuredTimes("owner", "curve", [0, 0], [Now.AddSeconds(0.25), Now.AddSeconds(0.5)], Now.AddSeconds(0.5));
        recordings.AddMeasuredTimes("owner", "curve", [1, 2], [Now.AddSeconds(1.25), Now.AddSeconds(2.5)], Now.AddSeconds(2.5));
        var trace = recordings.Stop("owner", "curve");
        Assert.True(trace.Passed);
        var run = new ResultRun { RunId = "raw-times", Started = Now, Ended = Now.AddSeconds(3), Rating = ResultRating.Pass };
        for (var index = 0; index < trace.Data.Channels.Count; index++)
            run.Waveforms.Add(new("wave" + index, 1, "curve", trace.Data.Channels[index]) { Recording = index == 0 ? trace.Data.Recording : null });
        var directory = Directory.CreateTempSubdirectory("tu-trace-time-");
        try
        {
            var database = new SqlRunDatabase(NativeSqliteFactory.Instance, $"Data Source={Path.Combine(directory.FullName, "data.db")}", new SqliteDialect());
            await database.StoreAsync(run, default);
            var restored = await database.LoadRunAsync(run.RunId, default);
            Assert.NotNull(restored);
            Assert.All(restored.Waveforms, wave => Assert.Null(wave.Data.DisplayWarning));
            Assert.Equal(new[] { 0.25, 1.25 }, restored.Waveforms.Single(wave => wave.Data.Channel == "U · Messwert").Data.Times);
            Assert.Equal(new[] { 0.5, 2.5 }, restored.Waveforms.Single(wave => wave.Data.Channel == "I · Messwert").Data.Times);
            Assert.Equal(1d, Assert.Single(restored.Waveforms.Single(wave => wave.Data.Channel == "I").Data.Values));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Timed_device_reads_preserve_actual_receipt_times_and_only_distinct_endpoints_overlap(bool independent)
    {
        var clock = new VirtualClock();
        var started = clock.Now;
        var a = new DelayedReader(clock, started, 0.02);
        var b = new DelayedReader(clock, started, 0.06);
        var hardware = new HardwareRegistry().Bind("a", a, "u", parallelReadEndpoint: "serial:1")
            .Bind("b", b, "u", parallelReadEndpoint: independent ? "serial:2" : "serial:1");
        var step = CreateBlock();
        step.Parameters["MaxPunkte"] = "4";
        Assert.Empty(BlockCatalog.Default.Rebuild(step));
        var run = new TestRun(Test(Group("loop").Add(step)), new TestRunOptions { Clock = clock, Hardware = hardware });
        Assert.Equal(ResultRating.Pass, (await run.RunAsync().Within()).Rating);
        var waveform = Assert.IsType<WaveformSet>(Assert.Single(run.Steps("capture")).Value);
        var source = waveform.Recording!;
        Assert.All(source.RawChannels, channel => Assert.Equal(4, channel.Count));
        Assert.Equal(0.02, source.RawChannels[0].TimeOf(0), 6);
        Assert.Equal(independent ? 0.06 : 0.08, source.RawChannels[1].TimeOf(0), 6);
        Assert.All(waveform.Channels.Where(wave => wave.Channel is "U" or "I"), wave => Assert.All(wave.Values, slope => Assert.Equal(1, slope, 6)));
    }

    [Fact]
    public void Independent_time_requires_additional_point_budget_for_full_channel_coverage()
    {
        var step = CreateBlock();
        step.Parameters["MaxPunkte"] = "3";
        Assert.Contains(BlockCatalog.Default.Rebuild(step), diagnostic => diagnostic.Contains("Punktlimit"));
        step.Parameters["MaxPunkte"] = "4";
        Assert.Empty(BlockCatalog.Default.Rebuild(step));

        // Conventional acquisition still accepts the original point limit.
        step.Parameters[TraceBlocks.IndependentTimeParameter] = "false";
        step.Parameters["MaxPunkte"] = "3";
        Assert.Empty(BlockCatalog.Default.Rebuild(step));
    }

    [Theory]
    [InlineData("Fallend", "", "")]
    [InlineData("", "-1", "5")]
    [InlineData("", "1", "")]
    [InlineData("Unbekannt", "", "5")]
    public void Invalid_trigger_configuration_is_rejected(string direction, string hysteresis, string start)
    {
        var step = CreateBlock();
        step.Parameters[TraceBlocks.SlopeStartParameter] = start + ";";
        step.Parameters[TraceBlocks.SlopeTriggerDirectionParameter] = direction + ";";
        step.Parameters[TraceBlocks.SlopeTriggerHysteresisParameter] = hysteresis + ";";
        Assert.NotEmpty(BlockCatalog.Default.Rebuild(step));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1;2")]
    public void Shared_trigger_requires_exactly_one_threshold(string input)
    {
        var step = CreateBlock();
        step.Parameters[TraceBlocks.SlopeTriggerModeParameter] = TraceBlocks.SlopeTriggerShared;
        step.Parameters[TraceBlocks.SlopeStartParameter] = input;
        Assert.NotEmpty(BlockCatalog.Default.Rebuild(step));
    }

    [Fact]
    public void Not_armed_trigger_stays_incomplete_and_safety_is_active_before_trigger()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null) { SlopeStartMinimum = 5, SlopeStartHysteresis = 1,
            SafetyMaximum = 7, SharedSlopeTrigger = true }, new("I", "A", null)], Now,
            maxGap: 10, slope: Limits, independentTimes: true);
        recordings.AddMeasuredTimes("owner", "curve", [6, 1], [Now.AddSeconds(0.125), Now.AddSeconds(0.25)], Now.AddSeconds(0.25));
        recordings.AddMeasuredTimes("owner", "curve", [8, 1], [Now.AddSeconds(1.125), Now.AddSeconds(1.25)], Now.AddSeconds(1.25));
        var result = recordings.Stop("owner", "curve");
        Assert.False(result.Passed);
        Assert.True(result.EarlyStop!.HardLimit);
        Assert.Equal(1.125, result.EarlyStop.Time);
        Assert.Equal(new[] { 0.125, 1.125 }, result.Data.Recording!.RawChannels[0].Times);
        Assert.Equal(new[] { 0.25, 1.25 }, result.Data.Recording.RawChannels[1].Times);
    }

    [Fact]
    public void Actual_channel_times_must_progress_and_cover_the_required_duration()
    {
        var recordings = new EnvelopeRecordings();
        recordings.Start("owner", "curve", [new("U", "V", null), new("I", "A", null)], Now,
            maxGap: 5, slope: Limits, independentTimes: true, duration: 2);
        recordings.AddMeasuredTimes("owner", "curve", [0, 0], [Now.AddSeconds(0.1), Now.AddSeconds(0.5)], Now.AddSeconds(0.5));
        recordings.AddMeasuredTimes("owner", "curve", [1, 1], [Now.AddSeconds(2.1), Now.AddSeconds(2.5)], Now.AddSeconds(2.5));
        Assert.False(recordings.IsEnded("owner", "curve"));
        Assert.Throws<ArgumentException>(() => recordings.AddMeasuredTimes("owner", "curve", [2, 2],
            [Now.AddSeconds(2.1), Now.AddSeconds(3)], Now.AddSeconds(3)));
        Assert.False(recordings.Stop("owner", "curve").Passed);
    }

    [Fact]
    public void Project_format_three_only_for_new_semantics()
    {
        var serializer = new ProjectSerializer();
        var step = CreateBlock();
        var project = new TestProject(Test(Group("loop").Add(step)));
        var json = serializer.Serialize(project);
        Assert.Equal(3, (int)JsonNode.Parse(json)!["formatVersion"]!);
        var old = JsonNode.Parse(json)!;
        old["formatVersion"] = 2;
        Assert.Throws<ProjectFormatException>(() => serializer.Deserialize(old.ToJsonString()));
        Assert.Equal(json, serializer.Serialize(serializer.Deserialize(json)));
        step.Parameters[TraceBlocks.IndependentTimeParameter] = "false";
        Assert.Equal(1, (int)JsonNode.Parse(serializer.Serialize(project))!["formatVersion"]!);
    }

    private static StepDefinition CreateBlock() => BlockCatalog.Default.Create(TraceBlocks.Record, "capture",
        parameters: new Dictionary<string, string>
        {
            ["Kanaele"] = "U,I", ["Einheiten"] = "V,V", ["Quelle"] = "Geräte", ["Ressourcen"] = "a,b",
            [TraceBlocks.EvaluationParameter] = TraceBlocks.PairSlope, ["SteigungMin"] = "-1.5", ["SteigungMax"] = "1.5",
            [TraceBlocks.IndependentTimeParameter] = "true", ["Dauer"] = "0.2", ["Intervall"] = "0.1"
        });

    private sealed class DelayedReader(IClock clock, DateTimeOffset start, double latency) : IHardwareAdapter
    {
        public string Name => "Delayed reader";
        public ChannelCapabilities GetCapabilities(string channel) => new("V", -100, 100);
        public async Task<double> ReadAsync(string channel, CancellationToken cancellationToken)
        {
            await clock.Delay(TimeSpan.FromSeconds(latency), cancellationToken);
            return (clock.MonotonicNow - start).TotalSeconds;
        }
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
