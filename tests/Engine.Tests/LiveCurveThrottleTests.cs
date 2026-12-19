using System.Reflection;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class LiveCurveThrottleTests
{
    private sealed class TimedDispatcher(VirtualClock clock) : IUiDispatcher
    {
        private readonly List<(DateTimeOffset Due, Action Work)> _items = [];
        public int Pending => _items.Count;
        public void Post(Action action) => PostBackground(action);
        public void PostBackground(Action action) => PostBackground(action, TimeSpan.Zero);
        public void PostBackground(Action action, TimeSpan delay) => _items.Add((clock.Now + delay, action));
        public void Drain()
        {
            while (_items.FindIndex(item => item.Due <= clock.Now) is var index && index >= 0)
            {
                var item = _items[index]; _items.RemoveAt(index); item.Work();
            }
        }
        public void Advance(int milliseconds)
        {
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds)); Drain();
        }
    }

    private sealed class Fixture
    {
        public VirtualClock Clock { get; }
        public StationCoordinator Coordinator { get; }
        public TestProject Project { get; }
        public TimedDispatcher Ui { get; }
        public StationViewModel Station { get; }
        public Action<EngineEvent> Handle { get; }
        public int Draws { get; private set; }
        public Fixture(int interval = 500, Fixture? shared = null)
        {
            Clock = shared?.Clock ?? new VirtualClock();
            Ui = shared?.Ui ?? new TimedDispatcher(Clock);
            Project = shared?.Project ?? new TestProject(Test(Group("loop")));
            var setup = shared?.Coordinator.Setup ?? StationSetup.Default(Project, 2);
            setup.Anzeige.KurveAktualisierungMs = interval;
            Coordinator = shared?.Coordinator ?? new StationCoordinator(setup, new ResourceManager());
            Station = new StationViewModel(setup.Stations[shared is null ? 0 : 1].Name, () => Project, Coordinator.Resources, Ui, clock: Clock, coordinator: Coordinator);
            Handle = typeof(StationViewModel).GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!
                .CreateDelegate<Action<EngineEvent>>(Station);
            Station.LiveWaveform.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(WaveformPlotViewModel.Count)) Draws++; };
            Ui.Drain();
        }

        public TraceUpdated Sample(int count, bool violation = false)
        {
            var samples = Enumerable.Range(0, count).Select(i => (double)i).ToArray();
            var quality = violation ? new EnvelopeTraceMetadata("band", "hash", "U", [0], [0], 1, 1, false).Encode() : null;
            return new(new WaveformSet([new Waveform("U", "V", 100, Clock.Now, samples, Quality: quality)]))
                { NodeId = "capture", Path = "Loop > Capture", Time = Clock.Now, RunId = "r", HasEnvelopeViolation = violation };
        }

        public void Send(int count, bool violation = false) => Handle(Sample(count, violation));
    }

    [Fact]
    public void Hundred_updates_per_second_are_coalesced_and_last_data_is_visible()
    {
        var f = new Fixture();
        for (var point = 1; point <= 100; point++)
        {
            f.Send(point);
            Assert.InRange(f.Ui.Pending, 0, 1);
            if (point == 1) Assert.Equal(1, f.Station.LiveWaveform.Count);
            f.Ui.Advance(10);
        }
        Assert.Equal(3, f.Draws);
        Assert.Equal(100, f.Station.LiveWaveform.Count);
        Assert.Equal(0, f.Ui.Pending);
    }

    [Fact]
    public void Violation_final_step_and_abort_flush_without_waiting_and_dut_reset_discards_old_data()
    {
        var f = new Fixture();
        f.Send(2);
        f.Ui.Advance(10);
        f.Send(3);
        Assert.Equal(2, f.Station.LiveWaveform.Count);
        f.Handle(f.Sample(4, true) with { HasEnvelopeViolation = null });
        Assert.True(f.Station.LiveWaveform.HasEnvelopeViolation);
        Assert.Equal(4, f.Station.LiveWaveform.Count);
        f.Send(5, true);
        Assert.Equal(4, f.Station.LiveWaveform.Count);
        f.Handle(new StepCompleted(ResultRating.Fail, f.Sample(6, true).Data, null, null, null, null, false)
            { NodeId = "capture", Path = "Capture", RunId = "r", Time = f.Clock.Now });
        Assert.Equal(6, f.Station.LiveWaveform.Count);
        f.Send(2);
        f.Send(3);
        f.Handle(new OperatorAbortRequested(1, "abort") { Time = f.Clock.Now, RunId = "r" });
        Assert.Equal(3, f.Station.LiveWaveform.Count);
        f.Send(4);
        f.Handle(new DutRunStarted("dut") { NodeId = "dut", Path = "DUT", Time = f.Clock.Now, RunId = "r" });
        Assert.False(f.Station.LiveWaveform.HasData);
        var draws = f.Draws;
        f.Ui.Advance(1000);
        Assert.Equal(draws, f.Draws);
        Assert.False(f.Station.LiveWaveform.HasData);
        f.Send(1);
        Assert.Equal(1, f.Station.LiveWaveform.Count);
        f.Send(7);
        f.Handle(new StateChanged(EngineState.Completed) { Time = f.Clock.Now, RunId = "r" });
        Assert.Equal(7, f.Station.LiveWaveform.Count);
    }

    [Fact]
    public void Delayed_callback_after_forced_draw_reserves_only_one_timer_and_uses_new_deadline()
    {
        var f = new Fixture();
        f.Send(1);
        f.Ui.Advance(100);
        f.Send(2);
        f.Send(3, true);
        f.Send(4, true);
        f.Ui.Advance(400);
        Assert.Equal(3, f.Station.LiveWaveform.Count);
        Assert.Equal(1, f.Ui.Pending);
        f.Ui.Advance(100);
        Assert.Equal(4, f.Station.LiveWaveform.Count);
        Assert.Equal(0, f.Ui.Pending);
    }

    [Fact]
    public void Two_stations_throttle_independently_at_their_own_deadlines()
    {
        var first = new Fixture(500);
        var second = new Fixture(500, first);
        Assert.Same(first.Coordinator, second.Coordinator);
        Assert.NotEqual(first.Station.Name, second.Station.Name);
        first.Send(1);
        first.Ui.Advance(100);
        second.Send(1);
        first.Send(2); second.Send(3);
        first.Ui.Advance(400);
        Assert.Equal(2, first.Station.LiveWaveform.Count);
        Assert.Equal(1, second.Station.LiveWaveform.Count);
        first.Ui.Advance(100);
        Assert.Equal(3, second.Station.LiveWaveform.Count);
    }

    [Fact]
    public void Completing_manual_point_steps_does_not_force_redraw_of_every_sample()
    {
        var f = new Fixture();
        var point = BlockCatalog.Default.Create(TraceBlocks.Point, "capture");
        var stop = BlockCatalog.Default.Create(TraceBlocks.Stop, "stop");
        var start = BlockCatalog.Default.Create(TraceBlocks.Start, "start");
        var run = new TestRun(Test(Group("loop").Add(start, point, stop)));
        typeof(StationViewModel).GetField("_run", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f.Station, run);
        f.Handle(new StepStarted { NodeId = "start", Path = "Start", Time = f.Clock.Now, RunId = "r" });
        for (var i = 1; i <= 5; i++)
        {
            f.Handle(new StepStarted { NodeId = point.Id, Path = point.Name, Time = f.Clock.Now, RunId = "r" });
            f.Send(i);
            f.Handle(new StepCompleted(ResultRating.NResult, null, null, null, null, null, false)
                { NodeId = point.Id, Path = point.Name, Time = f.Clock.Now, RunId = "r" });
            f.Ui.Advance(10);
        }
        Assert.Equal(1, f.Draws);
        Assert.Equal(1, f.Station.LiveWaveform.Count);
        f.Handle(new StepCompleted(ResultRating.Pass, null, null, null, null, null, false)
            { NodeId = stop.Id, Path = stop.Name, Time = f.Clock.Now, RunId = "r" });
        Assert.Equal(2, f.Draws);
        Assert.Equal(5, f.Station.LiveWaveform.Count);
    }

    [Fact]
    public void Four_thousand_capacitor_points_keep_the_pump_current_and_plot_at_the_tick()
    {
        var f = new Fixture();
        using var pump = new EngineEventPump(f.Ui, f.Handle);
        var voltage = Enumerable.Range(0, 4000).Select(i => 10 * (1 - Math.Exp(-i / 1000d))).ToArray();
        WaveformSet Data(int count) => new([
            new Waveform("U", "V", 1000, f.Clock.Now, voltage[..count]),
            new Waveform("U · Untergrenze", "V", 1000, f.Clock.Now, new double[count]),
            new Waveform("U · Obergrenze", "V", 1000, f.Clock.Now, Enumerable.Repeat(12d, count).ToArray()),
            new Waveform("U (Steigung)", "V/s", 1000, f.Clock.Now, voltage[..count])]);
        for (var point = 1; point <= 4000; point++)
        {
            pump.Enqueue(new TraceUpdated(Data(point)) { NodeId = "capture", Path = "Capture", Time = f.Clock.Now, RunId = "r", HasEnvelopeViolation = false });
            if (point % 100 == 0)
                pump.Enqueue(new StepCompleted(ResultRating.Pass, voltage[point - 1], "V", 0, 12, null, false)
                    { NodeId = "monitor-" + point, Path = "Monitor", Time = f.Clock.Now, RunId = "r" });
            f.Ui.Drain();
            f.Ui.Advance(1);
        }
        pump.Enqueue(new StepCompleted(ResultRating.Pass, Data(4000), null, null, null, null, false)
            { NodeId = "capture", Path = "Capture", Time = f.Clock.Now, RunId = "r" });
        f.Ui.Drain();
        Assert.Equal(0, pump.Backlog);
        Assert.Equal(4000, f.Station.LiveWaveform.Count);
        Assert.InRange(f.Draws, 8, 10);
        Assert.Contains(f.Station.Protocol, row => row.NodeId == "capture" && row.Rating == ResultRating.Pass);
        Assert.Equal(40, f.Station.Protocol.Count(row => row.NodeId?.StartsWith("monitor-", StringComparison.Ordinal) == true));
    }

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(500, true)]
    [InlineData(5000, true)]
    [InlineData(5001, false)]
    public void Display_settings_validate_and_roundtrip(int value, bool valid)
    {
        var dir = Directory.CreateTempSubdirectory("curve-display-");
        try
        {
            var store = new StationSetupStore(Path.Combine(dir.FullName, "stations.json"));
            File.WriteAllText(store.Path, "{}");
            var setup = store.Load()!;
            Assert.Equal(500, setup.Anzeige.KurveAktualisierungMs);
            setup.Anzeige.KurveAktualisierungMs = value;
            if (valid)
            {
                store.Save(setup);
                Assert.Equal(value, store.Load()!.Anzeige.KurveAktualisierungMs);
            }
            else
            {
                Assert.Throws<StationSetupException>(() => store.Save(setup));
                File.WriteAllText(store.Path, "{\"anzeige\":{\"kurveAktualisierungMs\":" + value + "}}");
                Assert.Throws<StationSetupException>(() => store.Load());
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void Editor_validates_and_preserves_pc_setting()
    {
        var project = new TestProject(Test(Group("loop")));
        var coordinator = new StationCoordinator(StationSetup.Default(project, 1), new ResourceManager());
        var page = new StationsViewModel(coordinator, new EditorViewModel(project), null, ImmediateDispatcher.Instance, () => false);
        Assert.Equal("500", page.CurveUpdateMs);
        page.CurveUpdateMs = "abc";
        page.Save(); Assert.True(page.HasConfigErrors);
        page.CurveUpdateMs = "750";
        page.Save();
        Assert.Equal(750, coordinator.Setup.Anzeige.KurveAktualisierungMs);
        page.RestoreSuggestionCommand.Execute(null);
        Assert.Equal("750", page.CurveUpdateMs);
        var denied = new StationsViewModel(coordinator, new EditorViewModel(project), null, ImmediateDispatcher.Instance, () => false, canManage: () => false);
        denied.CurveUpdateMs = "200";
        Assert.Equal("750", denied.CurveUpdateMs);
    }
}
