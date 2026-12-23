using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class OutputOnLimitTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
    }

    private static StationSetup Setup(bool shared = true) => new()
    {
        Devices = [new() { Id = "d", Name = "Quelle", Shared = shared }],
        Stations = [
            new() { Name = "A", Resources = [new() { Name = "CH1:OUT", Device = "d", Channel = "out", MaxEinschaltdauer = 3, RequiresLock = shared },
                new() { Name = "unlimited", Device = "d", Channel = "other", RequiresLock = shared }] },
            new() { Name = "B", Resources = [new() { Name = "Alias", Device = "d", Channel = "out", RequiresLock = shared }] }
        ]
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Watchdog_observes_idle_and_paused_outputs_warns_once_and_trips_at_limit(bool paused)
    {
        var clock = new Clock();
        var tracker = new OutputOnTracker(clock);
        var channel = tracker.Register("d", "out", "A", "CH1:OUT", 3, null);
        var trips = new List<SafetyWatchdogTrip>();
        var warnings = new List<OutputOnSnapshot>();
        IReadOnlyList<SafetyRunSnapshot> runs = paused ? [new("run", "A", true, new())] : [];
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => runs, trips.Add, clock,
            [new OutputOnWatchdogRule(tracker, warnings.Add)]);
        channel.Written("A", "CH1:OUT", 1);
        clock.Advance(2); watchdog.Check();
        Assert.Empty(warnings); Assert.Empty(trips);
        clock.Advance(.4); watchdog.Check(); watchdog.Check();
        Assert.Single(warnings);
        channel.Written("B", "Alias", 2); // does not restart or change original on-time
        clock.Advance(.6); watchdog.Check(); watchdog.Check();
        Assert.Contains("CH1:OUT (A)", Assert.Single(trips).Cause.Message);
        Assert.Contains("erlaubt 3 s", trips[0].Cause.Message);
    }

    [Fact]
    public void Output_limit_still_trips_during_intentional_exit_dialog()
    {
        var clock = new Clock();
        var tracker = new OutputOnTracker(clock);
        var channel = tracker.Register("d", "out", "A", "OUT", 3, null);
        var trips = new List<SafetyWatchdogTrip>();
        var runs = new[] { new SafetyRunSnapshot("run", "A", false, new(), TimeSpan.FromSeconds(1)) { PendingExitOperatorDialog = "dialog" } };
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => runs, trips.Add, clock, [new OutputOnWatchdogRule(tracker)]);
        channel.Written("A", "OUT", 1);
        watchdog.Check(); clock.Advance(3); watchdog.Check();
        Assert.Contains("erlaubt 3 s", Assert.Single(trips).Cause.Message);
    }

    [Fact]
    public async Task Aliases_share_time_and_unlimited_and_local_channels_do_not()
    {
        var clock = new Clock();
        var tracker = new OutputOnTracker(clock);
        var pool = new DevicePool { Outputs = tracker };
        var setup = Setup();
        var project = new TestProject(Test(Group("loop")));
        var a = StationHardware.Build(setup, "A", project, pool);
        var b = StationHardware.Build(setup, "B", project, pool);
        var channel = Assert.IsType<OutputOnChannel>(a.Resolve("CH1:OUT").OutputActivity);
        Assert.Same(channel, b.Resolve("Alias").OutputActivity);
        Assert.Null(a.Resolve("unlimited").OutputActivity);
        await b.Resolve("Alias").WriteAsync(1, default);
        clock.Advance(2);
        await a.Resolve("CH1:OUT").WriteAsync(0, default);
        Assert.Null(channel.Snapshot());
        await a.Resolve("CH1:OUT").WriteAsync(1, default);
        clock.Advance(1);
        Assert.Equal(TimeSpan.FromSeconds(1), channel.Snapshot()!.Elapsed);
        Assert.Equal("A", channel.Snapshot()!.Station);
        await a.Resolve("unlimited").WriteAsync(1, default);
        Assert.Single(tracker.Channels);
        Assert.Throws<InvalidOperationException>(pool.Reset);
        tracker.ConfirmSafe("other");
        Assert.True(channel.IsOn);
        tracker.ConfirmSafe("d");
        pool.Reset();
        Assert.Empty(tracker.Channels);
        var local = Setup(false);
        a = StationHardware.Build(local, "A", project, pool);
        b = StationHardware.Build(local, "B", project, pool);
        Assert.NotNull(a.Resolve("CH1:OUT").OutputActivity);
        Assert.Null(b.Resolve("Alias").OutputActivity);
    }

    [Fact]
    public async Task Actual_engine_write_and_curve_commands_are_observed_only_after_success()
    {
        var clock = new Clock();
        var tracker = new OutputOnTracker(clock);
        var channel = tracker.Register("d", "out", "A", "R", 3, .5);
        var adapter = new SimulationAdapter();
        adapter.Channel("out", new("V", 0, 5));
        adapter.ConfigureOutput("out", new("fixture", "V", 0, 5, ["x"], [10], false, 10), new Dictionary<string, string>());
        var registry = new HardwareRegistry().Bind("R", adapter, "out", outputActivity: channel, station: "A");
        var curve = new OutputCurve("c", 10, null, [new("x", "V", [1d, 2d])]);
        var work = new StepDefinition("write", "write", new DelegateAction(async ctx =>
        {
            await ctx.WriteAsync("R", .5);
            Assert.False(channel.IsOn);
            await ctx.WriteAsync("R", .51);
            clock.Advance(2);
            Assert.Equal(TimeSpan.FromSeconds(2), channel.Snapshot()!.Elapsed);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => ctx.WriteAsync("R", -1));
            Assert.True(channel.IsOn);
            await ctx.WriteAsync("R", 0);
            Assert.False(channel.IsOn);
            await ctx.CurveOutputAsync("R", CurveCommand.Load, curve);
            await ctx.CurveOutputAsync("R", CurveCommand.Transfer, null);
            Assert.False(channel.IsOn);
            await ctx.CurveOutputAsync("R", CurveCommand.Start, null);
            Assert.True(channel.IsOn);
            clock.Advance(3);
            Assert.NotNull(new OutputOnWatchdogRule(tracker).Evaluate([], clock.GetUtcNow()));
            await ctx.CurveOutputAsync("R", CurveCommand.Stop, null);
            Assert.False(channel.IsOn);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(work)), new() { Hardware = registry });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("write")).Rating);
    }

    [Fact]
    public async Task Confirmed_safe_state_and_emergency_clear_all_outputs()
    {
        var setup = Setup(false);
        setup.Stations[0].Resources[1].MaxEinschaltdauer = 6;
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        foreach (var binding in registry.Bindings) await binding.WriteAsync(1, default);
        Assert.All(coordinator.Pool.Outputs.Channels, channel => Assert.True(channel.IsOn));
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.All(coordinator.Pool.Outputs.Channels, channel => Assert.False(channel.IsOn));
        foreach (var binding in registry.Bindings) await binding.WriteAsync(1, default);
        Assert.Empty(coordinator.SafeStateAllEmergency());
        Assert.False(coordinator.Pool.Outputs.HasActive);
    }

    [Fact]
    public void Configuration_validation_clone_and_admin_audit()
    {
        var setup = Setup(false);
        setup.Stations[0].Resources[0].MaxEinschaltdauer = null;
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var project = new TestProject(Test(Group("loop")));
        var admin = false;
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false, canManage: () => admin);
        var output = page.Rows.First();
        var audit = new List<string>();
        page.ShutdownAudited += (_, action, detail) => audit.Add(action + " " + detail);
        output.OutputLimitText = "3";
        Assert.Null(output.Assignment.MaxEinschaltdauer);
        admin = true;
        Assert.True(output.CanEditOutputLimit);
        output.OutputLimitText = "abc";
        page.Save();
        Assert.Null(coordinator.Setup.Stations[0].Resources[0].MaxEinschaltdauer);
        output.OutputLimitText = "3";
        output.OutputThresholdText = "1";
        page.Save();
        Assert.Equal(3, coordinator.Setup.Clone().Stations[0].Resources[0].MaxEinschaltdauer);
        Assert.Equal(1, coordinator.Setup.Stations[0].Resources[0].EinWenn);
        Assert.Contains("Einschaltdauer geändert", Assert.Single(audit));
        var mismatch = Setup();
        mismatch.Stations[1].Resources[0].MaxEinschaltdauer = 2;
        Assert.Throws<StationSetupException>(mismatch.ValidateSafety);
        mismatch.Stations[1].Resources[0].MaxEinschaltdauer = 3;
        mismatch.ValidateSafety();
        mismatch.Stations[0].Resources[0].EinWenn = double.NaN;
        Assert.Throws<StationSetupException>(mismatch.ValidateSafety);
    }
    [Theory]
    [InlineData("AC6802B", "OUT", 3, true)]
    [InlineData("AC6802B", "out", .1, true)]
    [InlineData("AC6802B", "VOLT", 3, false)]
    [InlineData("AC6802B", "OUT", 3600, false)]
    [InlineData("UNKNOWN", "OUT", 3, false)]
    public async Task Documented_ac_watchdog_is_armed_before_output_and_disarmed_on_off(string model, string channel, double seconds, bool supported)
    {
        await using var lab = new SimulatedLab();
        using var session = new ScpiSession(lab.AcSource.Resource, TimeSpan.FromSeconds(2));
        using var driver = new KeysightAc6800Source(model, session);
        driver.ConfigureOutputWatchdog(channel, seconds);
        await driver.WriteAsync("OUT", 1, default);
        var commands = driver.Log.ToArray();
        Assert.Equal(supported, commands.Any(line => line.Contains("OUTP:PROT:WDOG ON", StringComparison.Ordinal)));
        if (supported)
        {
            Assert.Contains(commands, line => line.Contains($"OUTP:PROT:WDOG:DEL {Math.Ceiling(seconds + 1)}", StringComparison.Ordinal));
            Assert.True(Array.FindIndex(commands, line => line.Contains("OUTP:PROT:WDOG ON", StringComparison.Ordinal)) <
                        Array.FindIndex(commands, line => line.Contains("OUTP ON", StringComparison.Ordinal)));
            Assert.Equal(1, await session.QueryDoubleAsync("OUTP:PROT:WDOG?"));
        }
        await driver.WriteAsync("OUT", 1, default);
        Assert.Equal(supported ? 1 : 0, driver.Log.Count(line => line.Contains("OUTP:PROT:WDOG ON", StringComparison.Ordinal)));
        await driver.WriteAsync("OUT", 0, default);
        Assert.False(lab.Bench.AcOn);
        if (supported) Assert.Equal(0, await session.QueryDoubleAsync("OUTP:PROT:WDOG?"));
        await driver.WriteAsync("OUT", 1, default);
        await driver.SafeStateAsync(default);
        Assert.False(lab.Bench.AcOn);
        if (supported) Assert.Equal(0, await session.QueryDoubleAsync("OUTP:PROT:WDOG?"));
    }

    [Fact]
    public async Task Shared_three_phase_group_maps_to_the_same_physical_phase_watchdogs()
    {
        await using var lab = new SimulatedLab();
        var setup = Setup();
        setup.Devices[0].Adapter = ThreePhaseAcSource.AdapterName;
        setup.Devices[0].Model = "AC6802B";
        setup.Devices[0].Resource = string.Join(';', Enumerable.Repeat(lab.AcSource.Resource, 3));
        setup.Stations[0].Resources[0].Channel = "ALLE:OUT";
        setup.Stations[1].Resources[0].Channel = "L1:OUT";
        setup.Stations[0].Resources.RemoveAt(1);
        var clock = new Clock();
        var pool = new DevicePool { Outputs = new(clock) };
        var project = new TestProject(Test(Group("loop")));
        var first = StationHardware.Build(setup, "A", project, pool);
        var second = StationHardware.Build(setup, "B", project, pool);
        await first.Resolve("CH1:OUT").WriteAsync(1, default);
        Assert.Equal(3, pool.Outputs.Channels.Count());
        Assert.All(pool.Outputs.Channels, channel => Assert.True(channel.IsOn));
        await second.Resolve("Alias").WriteAsync(0, default);
        Assert.Equal(2, pool.Outputs.Channels.Count(channel => channel.IsOn));
        await first.Resolve("CH1:OUT").WriteAsync(0, default);
        Assert.False(pool.Outputs.HasActive);
        pool.Reset();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Three_phase_write_reports_completed_phases_before_later_phase_finishes(bool fails)
    {
        var setup = Setup();
        setup.Devices[0].Adapter = ThreePhaseAcSource.AdapterName;
        setup.Devices[0].Model = "AC6802B";
        setup.Devices[0].Resource = "fixture;fixture;fixture";
        setup.Stations[0].Resources[0].Channel = "ALLE:OUT";
        setup.Stations[0].Resources.RemoveAt(1);
        setup.Stations[1].Resources[0].Channel = "L1:OUT";
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new Clock();
        var pool = new DevicePool { Outputs = new(clock) };
        var phases = new ThreePhaseAcSource("fixture", [
            new PhaseDriver(),
            new PhaseDriver(async () =>
            {
                entered.SetResult();
                await release.Task;
                if (fails) throw new InstrumentException("Phase 2 failed");
            }),
            new PhaseDriver()
        ]);
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(pool, "_devices").Add("d", phases);
        var registry = StationHardware.Build(setup, "A", new TestProject(Test(Group("loop"))), pool);
        var pending = registry.Resolve("CH1:OUT").WriteAsync(1, default);
        var first = pool.Outputs.Find("d", "L1:OUT")!;
        var second = pool.Outputs.Find("d", "L2:OUT")!;
        var third = pool.Outputs.Find("d", "L3:OUT")!;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(first.IsOn);
            Assert.False(second.IsOn);
            Assert.False(third.IsOn);
            clock.Advance(3);
            Assert.True(pool.Outputs.HasExpired);
        }
        finally { release.TrySetResult(); }
        if (fails) await Assert.ThrowsAsync<InstrumentException>(() => pending);
        else await pending;
        Assert.Equal(3, first.Snapshot()!.Elapsed.TotalSeconds);
        Assert.Equal(!fails, second.IsOn);
        Assert.Equal(!fails, third.IsOn);
        if (!fails) Assert.Equal(TimeSpan.Zero, second.Snapshot()!.Elapsed);
        await phases.SafeStateAsync(default);
        pool.Outputs.ConfirmSafe("d");
        pool.Reset();
    }

    [Theory]
    [InlineData(false, "normal")]
    [InlineData(false, "emergency")]
    [InlineData(false, "sequence")]
    [InlineData(true, "normal")]
    [InlineData(true, "emergency")]
    [InlineData(true, "sequence")]
    public async Task Daq_safe_state_preserves_timers_for_omitted_and_energized_outputs(bool daqmx, string mode)
    {
        var clock = new Clock();
        var setup = new StationSetup();
        var channels = daqmx ? new[] { "Dev1/port1/line0", "Dev1/port1/line1", "Dev1/port1/line2", "Dev1/ao0" }
            : new[] { "DAC0", "DIO0", "DAC1" };
        var options = new Dictionary<string, string> { ["Sichere Ausgänge"] = $"{channels[0]}=0;{channels[1]}=1" };
        var config = new DeviceConfig { Id = "d", Name = "DAQ", Shared = true, Options = options,
            Adapter = daqmx ? DaqmxDevice.AdapterName : DaqModels.Simulation, Model = daqmx ? "USB-6211" : "T7",
            Resource = daqmx ? "Dev1" : "limit-" + mode };
        setup.Devices.Add(config);
        var station = new StationConfig { Name = "A", Resources = channels.Select(channel => new ResourceAssignment
            { Name = channel, Device = "d", Channel = channel, MaxEinschaltdauer = 3 }).ToList() };
        setup.Stations.Add(station);
        if (mode == "sequence")
            station.Abschaltsequenz = new() { AbschliessendAlleGeraete = false,
                Schritte = [new() { Art = ShutdownStepKind.GeraetSicher, Geraet = "d", Zeitbudget = 2 }] };
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        using IInstrumentDriver driver = daqmx
            ? new DaqmxDevice("Dev1", new SimulatedDaqmxApi(false), new InstrumentOptions(options))
            : new DaqIoDevice(config.Adapter, config.Model!, config.Resource!, new InstrumentOptions(options));
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", driver);
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        foreach (var binding in registry.Bindings) await binding.WriteAsync(1, default);
        clock.Advance(3);
        var problems = mode == "emergency" ? coordinator.SafeStateAllEmergency() : await coordinator.SafeStateAsync("A");
        Assert.NotEmpty(problems);
        Assert.False(coordinator.Pool.Outputs.Find("d", channels[0].ToUpperInvariant())!.IsOn);
        foreach (var channel in channels.Skip(1).Take(2))
        {
            var active = coordinator.Pool.Outputs.Find("d", channel.ToUpperInvariant())!;
            Assert.True(active.IsOn);
            Assert.Equal(3, active.Snapshot()!.Elapsed.TotalSeconds);
        }
        if (daqmx) Assert.False(coordinator.Pool.Outputs.Find("d", channels[3].ToUpperInvariant())!.IsOn);
        Assert.True(coordinator.Pool.Outputs.HasExpired);
        Assert.NotNull(new OutputOnWatchdogRule(coordinator.Pool.Outputs).Evaluate([], clock.GetUtcNow()));
        foreach (var binding in registry.Bindings) await binding.WriteAsync(0, default);
        Assert.False(coordinator.Pool.Outputs.HasActive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Daq_safe_state_with_empty_or_complete_map_confirms_only_written_outputs(bool covered)
    {
        var clock = new Clock();
        var options = new Dictionary<string, string>();
        if (covered) options["Sichere Ausgänge"] = "dac0=0";
        var setup = new StationSetup
        {
            Devices = [new() { Id = "d", Name = "DAQ", Adapter = DaqModels.Simulation, Model = "T7",
                Resource = "limit-coverage-" + covered, Shared = true, Options = options }],
            Stations = [new() { Name = "A", Resources = [new() { Name = "R", Device = "d", Channel = "DAC0", MaxEinschaltdauer = 3 }] }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        using var driver = new DaqIoDevice(DaqModels.Simulation, "T7", setup.Devices[0].Resource!, new InstrumentOptions(options));
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", driver);
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        await registry.Resolve("R").WriteAsync(1, default);
        var output = coordinator.Pool.Outputs.Find("d", "DAC0")!;
        clock.Advance(3);
        var problems = await coordinator.SafeStateAsync("A");
        Assert.Equal(covered, problems.Count == 0);
        Assert.Equal(!covered, output.IsOn);
        Assert.Equal(!covered, coordinator.Pool.Outputs.HasExpired);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Startup_safe_state_tracks_output_before_any_registry_exists(bool daqmx, bool energize)
    {
        var clock = new Clock();
        var channel = daqmx ? "Dev1/port1/line0" : "DIO0";
        var options = new Dictionary<string, string> { ["Sichere Ausgänge"] = $"{channel}={(energize ? 1 : 0)}" };
        var setup = new StationSetup
        {
            Devices = [new() { Id = "d", Name = "DAQ", Adapter = daqmx ? DaqmxDevice.AdapterName : DaqModels.Simulation,
                Model = daqmx ? "USB-6211" : "T7", Resource = daqmx ? "Dev1" : "startup-limit-" + energize, Shared = true, Options = options }],
            Stations = [new() { Name = "A", Resources = [new() { Name = "R", Device = "d", Channel = channel, MaxEinschaltdauer = 3 }] }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        using IInstrumentDriver driver = daqmx
            ? new DaqmxDevice("Dev1", new SimulatedDaqmxApi(false), new InstrumentOptions(options))
            : new DaqIoDevice(DaqModels.Simulation, "T7", setup.Devices[0].Resource!, new InstrumentOptions(options));
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", driver);
        Assert.Empty(coordinator.Pool.Outputs.Channels);
        var startup = await coordinator.InitializeSafeStateAsync();
        Assert.Equal(!energize, startup["A"].Count == 0);
        Assert.False(coordinator.StartupPending);
        var output = coordinator.Pool.Outputs.Find("d", channel.ToUpperInvariant())!;
        Assert.NotNull(output);
        Assert.Equal(energize, output.IsOn);
        clock.Advance(3);
        Assert.Equal(energize, coordinator.Pool.Outputs.HasExpired);
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        Assert.Same(output, coordinator.Pool.Outputs.Find("d", channel.ToUpperInvariant()));
        Assert.Equal(energize, coordinator.Pool.Outputs.HasExpired);
        Assert.Equal(energize, new OutputOnWatchdogRule(coordinator.Pool.Outputs).Evaluate([], clock.GetUtcNow()) is not null);
        await registry.Resolve("R").WriteAsync(0, default);
        Assert.False(coordinator.Pool.Outputs.HasActive);
    }

    [Fact]
    public async Task Invalid_startup_output_limit_does_not_prevent_safe_state_attempt()
    {
        var setup = Setup();
        setup.Stations[0].Resources[0].MaxEinschaltdauer = -1;
        setup.Devices[0].Adapter = DaqModels.Simulation;
        setup.Devices[0].Model = "T7";
        setup.Devices[0].Resource = "invalid-startup-limit";
        var device = setup.Devices[0];
        using var driver = new DaqIoDevice(device.Adapter, device.Model!, device.Resource!,
            DaqIoTests.Options(("Sichere Ausgänge", "DAC0=0")));
        await driver.WriteAsync("DAC0", 1, default);
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", driver);
        var result = await coordinator.InitializeSafeStateAsync();
        Assert.Contains(result["A"], problem => problem.Contains("Einschaltdauer-Konfiguration"));
        Assert.False(coordinator.StartupPending);
        Assert.Contains(driver.Log, line => line.Contains("Setzen DAC0: 0"));
    }

    private sealed class PhaseDriver(Func<Task>? write = null) : IInstrumentDriver
    {
        public string Name => "fixture";
        public string Adapter => "fixture";
        public string Model => "fixture";
        public string Resource => "fixture";
        public IReadOnlyList<InstrumentChannel> Channels => [new("OUT", "", 0, 1, ChannelAccess.ReadWrite, "")];
        public IReadOnlyList<string> Log => [];
        public ChannelCapabilities GetCapabilities(string channel) => new("", 0, 1);
        public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => write?.Invoke() ?? Task.CompletedTask;
        public Task SafeStateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<InstrumentProbe> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult(new InstrumentProbe(true, "fixture", [], []));
        public void Dispose() { }
    }

    [Fact]
    public async Task Expired_output_triggers_actual_pc_emergency_and_confirms_simulation_off()
    {
        var clock = new Clock();
        var setup = Setup(false);
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        var binding = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop")))).Resolve("CH1:OUT");
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => [],
            trip => emergency.Trigger(trip.Cause), clock, [new OutputOnWatchdogRule(coordinator.Pool.Outputs)]);
        await binding.WriteAsync(1, default);
        clock.Advance(2.99); watchdog.Check();
        Assert.False(emergency.IsActive);
        clock.Advance(.01); watchdog.Check();
        var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(result.Problems);
        Assert.Equal(0, ((SimulationAdapter)binding.Adapter).GetOutput(binding.Channel));
        Assert.False(coordinator.Pool.Outputs.HasActive);
    }

    [Fact]
    public void Read_only_invalid_thresholds_and_duration_are_rejected()
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = Setup(false);
        var assignment = setup.Stations[0].Resources[0];
        foreach (var invalid in new[] { 0d, -1, double.PositiveInfinity, int.MaxValue + 1d })
        {
            assignment.MaxEinschaltdauer = invalid;
            Assert.Throws<StationSetupException>(setup.ValidateSafety);
        }
        assignment.MaxEinschaltdauer = 3;
        setup.Devices[0].Adapter = Keysight3446xDmm.AdapterName;
        setup.Devices[0].Model = "34465A";
        setup.Devices[0].Resource = "TCPIP::localhost::5025::SOCKET";
        setup.Devices[0].Shared = true;
        foreach (var station in setup.Stations)
            foreach (var r in station.Resources) { r.Channel = "VDC"; r.RequiresLock = true; }
        Assert.Contains(StationHardware.Check(setup, project), issue => issue.IsError && issue.Text.Contains("Einschaltdauer"));
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false);
        var readOnly = page.Rows.First();
        readOnly.OutputLimitText = "10";
        Assert.Equal(3, readOnly.Assignment.MaxEinschaltdauer);
        readOnly.OutputLimitText = "";
        Assert.Null(readOnly.Assignment.MaxEinschaltdauer);
        Assert.False(readOnly.CanEditOutputLimit);
        readOnly.OutputLimitText = "3";
        Assert.Null(readOnly.Assignment.MaxEinschaltdauer);
        Assert.Throws<StationSetupException>(() => coordinator.BuildRegistry("A", project));
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData("L1=1", 1)]
    public async Task Generator_curve_and_scalar_output_enable_share_mapping(string? map, int count)
    {
        await using var lab = new SimulatedLab();
        var setup = Setup();
        var device = setup.Devices[0];
        device.Adapter = Keysight33500Generator.AdapterName;
        device.Model = "33522B";
        device.Resource = lab.Generator.Resource;
        if (map is not null) device.Options = new() { ["Kurvenkanäle"] = map };
        setup.Stations[0].Resources[0].Channel = "ARB";
        setup.Stations[0].Resources.RemoveAt(1);
        setup.Stations[1].Resources[0].Channel = "CH1:OUT";
        var pool = new DevicePool();
        var project = new TestProject(Test(Group("loop")));
        var a = StationHardware.Build(setup, "A", project, pool).Resolve("CH1:OUT");
        var b = StationHardware.Build(setup, "B", project, pool).Resolve("Alias");
        Assert.Equal(count, pool.Outputs.Channels.Count());
        a.ReportCurve(true);
        Assert.All(pool.Outputs.Channels, channel => Assert.True(channel.IsOn));
        await b.WriteAsync(0, default);
        Assert.Equal(count - 1, pool.Outputs.Channels.Count(channel => channel.IsOn));
        a.ReportCurve(false);
        Assert.False(pool.Outputs.HasActive);
        pool.Reset();
    }

    [Fact]
    public async Task Unsupported_reported_model_does_not_receive_watchdog_or_output_on()
    {
        var bench = new SimulatedBench();
        await using var server = new ScpiSimulatorServer(new AcSourceSimulator("not-AC6800B", bench));
        using var driver = new KeysightAc6800Source("AC6802B", new ScpiSession(server.Resource, TimeSpan.FromSeconds(2)));
        driver.ConfigureOutputWatchdog("OUT", 3);
        await Assert.ThrowsAsync<InstrumentException>(() => driver.WriteAsync("OUT", 1, default));
        Assert.False(bench.AcOn);
        Assert.DoesNotContain(driver.Log, line => line.Contains("OUTP:PROT:WDOG ON", StringComparison.Ordinal));
    }

    private sealed class UnconfirmedWatchdog : ScpiDeviceSimulator
    {
        public UnconfirmedWatchdog(SimulatedBench bench) : base("AC6802B", bench) { }
        protected override object? Handle(string command, string upper, byte[]? block)
        {
            if (upper == "OUTP:PROT:WDOG:DEL?") return 4;
            if (upper == "OUTP:PROT:WDOG?") return 0;
            return null;
        }
    }

    [Fact]
    public async Task Unconfirmed_device_timer_prevents_output_on_and_is_not_treated_as_armed()
    {
        await using var server = new ScpiSimulatorServer(new UnconfirmedWatchdog(new SimulatedBench()));
        using var driver = new KeysightAc6800Source("AC6802B", new ScpiSession(server.Resource, TimeSpan.FromSeconds(2)));
        driver.ConfigureOutputWatchdog("OUT", 3);
        await Assert.ThrowsAsync<InstrumentException>(() => driver.WriteAsync("OUT", 1, default));
        await Assert.ThrowsAsync<InstrumentException>(() => driver.WriteAsync("OUT", 1, default));
        Assert.Equal(2, driver.Log.Count(line => line.Contains("OUTP:PROT:WDOG ON", StringComparison.Ordinal)));
        Assert.DoesNotContain(driver.Log, line => line.Contains("OUTP ON", StringComparison.Ordinal));
        await driver.SafeStateAsync(default);
        Assert.Contains(driver.Log, line => line.Contains("OUTP:PROT:WDOG OFF", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Shutdown_sequence_tracks_successful_set_and_device_safe_operations()
    {
        var setup = Setup(false);
        var station = setup.Stations[0];
        station.Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte =
            [new() { Art = ShutdownStepKind.Setzen, Ressource = "CH1:OUT", Wert = 1, Zeitbudget = 1 }] };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        var monitored = Assert.IsType<OutputOnChannel>(registry.Resolve("CH1:OUT").OutputActivity);
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.True(monitored.IsOn);
        station.Abschaltsequenz.Schritte =
            [new() { Art = ShutdownStepKind.Setzen, Ressource = "CH1:OUT", Wert = 0, Zeitbudget = 1 }];
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.False(monitored.IsOn);
        await registry.Resolve("CH1:OUT").WriteAsync(1, default);
        station.Abschaltsequenz.Schritte = [new() { Art = ShutdownStepKind.GeraetSicher, Geraet = "d", Zeitbudget = 1 }];
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.False(monitored.IsOn);
    }

    [Fact]
    public void Unconfirmed_output_retrips_after_acknowledgement_but_not_during_emergency()
    {
        var clock = new Clock();
        var tracker = new OutputOnTracker(clock);
        var channel = tracker.Register("d", "out", "A", "R", 3, null);
        var trips = 0;
        var emergencyActive = false;
        using var watchdog = new SafetyWatchdog(new ImmediateDispatcher(), () => [],
            _ => { trips++; emergencyActive = true; }, clock, [new OutputOnWatchdogRule(tracker)],
            emergencyActive: () => emergencyActive);
        channel.Written("A", "R", 1);
        clock.Advance(3);
        watchdog.Check(); watchdog.Check();
        Assert.Equal(1, trips);
        emergencyActive = false;
        watchdog.Check();
        Assert.Equal(2, trips);
        channel.ConfirmOff();
        emergencyActive = false;
        watchdog.Check();
        Assert.Equal(2, trips);
    }

    [Fact]
    public void Expired_output_blocks_new_run_even_before_watchdog_trip_or_after_acknowledgement()
    {
        var clock = new Clock();
        var coordinator = new StationCoordinator(Setup(), new ResourceManager(), outputTimeProvider: clock);
        var channel = coordinator.Pool.Outputs.Register("d", "out", "A", "R", 3, null);
        channel.Written("A", "R", 1);
        clock.Advance(3);
        var definition = Test(Group("loop"));
        Assert.Contains("Einschaltdauer", coordinator.TryBeginRun("B", definition));
        channel.ConfirmOff();
        Assert.Null(coordinator.TryBeginRun("B", definition));
        coordinator.EndRun("B");
    }

    [Fact]
    public void Invalid_device_channel_and_communication_types_cannot_configure_limit()
    {
        var setup = Setup(false);
        var assignment = setup.Stations[0].Resources[0];
        assignment.Device = "missing";
        Assert.Throws<StationSetupException>(setup.ValidateSafety);
        assignment.Device = "d";
        assignment.Channel = "";
        Assert.Throws<StationSetupException>(setup.ValidateSafety);
        assignment.Channel = "out";
        setup.Devices[0].Adapter = Testumgebung.Instruments.Communication.StreamDevice.TelnetAdapter;
        Assert.Throws<StationSetupException>(setup.ValidateSafety);
    }

    [Fact]
    public void Nonfinite_writes_do_not_falsely_confirm_output_off()
    {
        var tracker = new OutputOnTracker(new Clock());
        var channel = tracker.Register("d", "out", "A", "R", 3, .5);
        channel.Written("", "", double.NaN);
        Assert.True(channel.IsOn);
        Assert.Equal("A", channel.Snapshot()!.Station);
        Assert.Equal("R", channel.Snapshot()!.Resource);
        channel.Written("A", "R", 0);
        Assert.False(channel.IsOn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Invalid_output_limit_draft_does_not_break_shutdown_fingerprint_hint(bool threshold)
    {
        var setup = Setup(false);
        var station = setup.Stations[0];
        station.Abschaltsequenz = new();
        var project = new TestProject(Test(Group("loop")));
        station.AbschaltsequenzTestHash = ShutdownSequenceEditorValidation.Fingerprint(setup, station, project);
        Assert.False(ShutdownSequenceEditorValidation.NeedsTest(setup, station, project));
        if (threshold) station.Resources[0].EinWenn = double.NaN;
        else station.Resources[0].MaxEinschaltdauer = double.NaN;
        Assert.True(ShutdownSequenceEditorValidation.NeedsTest(setup, station, project));
        Assert.Throws<StationSetupException>(setup.ValidateSafety);
    }

    [Fact]
    public void Simulation_protocol_resources_are_not_offered_as_scalar_outputs()
    {
        var setup = Setup(false);
        var assignment = setup.Stations[0].Resources[0];
        var project = new TestProject(Test(Group("loop")));
        project.SimulationComm.Add(new SimulatedComm(assignment.Name, assignment.Channel, CommKind.Stream, ""));
        Assert.Contains(StationHardware.Check(setup, project), issue => issue.IsError && issue.Text.Contains("Kommunikationskanäle"));
        assignment.MaxEinschaltdauer = null;
        var page = new StationsViewModel(new StationCoordinator(setup, new ResourceManager()), new(project), null,
            new ImmediateDispatcher(), () => false);
        Assert.False(page.Rows.First().CanEditOutputLimit);
    }

    [Theory]
    [InlineData("E3631A", true)]
    [InlineData(" E3631A ", true)]
    [InlineData("E36312A", false)]
    public async Task Supply_enable_aliases_track_actual_global_or_individual_output(string model, bool sharedEnable)
    {
        await using var lab = new SimulatedLab();
        var clock = new Clock();
        var pool = new DevicePool { Outputs = new(clock) };
        var setup = Setup();
        setup.Devices[0].Adapter = KeysightE36300Supply.AdapterName;
        setup.Devices[0].Model = model;
        setup.Devices[0].Resource = lab.Supply.Resource;
        setup.Stations[0].Resources[0].Channel = "CH1:OUT";
        setup.Stations[0].Resources[1].Channel = "CH3:OUT";
        setup.Stations[1].Resources[0].Channel = "ch2:out";
        var project = new TestProject(Test(Group("loop")));
        var a = StationHardware.Build(setup, "A", project, pool);
        var b = StationHardware.Build(setup, "B", project, pool);
        var monitored = Assert.IsType<OutputOnChannel>(a.Resolve("CH1:OUT").OutputActivity);
        var alias = b.Resolve("Alias");
        Assert.Equal(sharedEnable, ReferenceEquals(monitored, alias.OutputActivity));
        await alias.WriteAsync(1, default);
        clock.Advance(3);
        Assert.Equal(sharedEnable, monitored.IsOn);
        Assert.Equal(sharedEnable, new OutputOnWatchdogRule(pool.Outputs).Evaluate([], clock.GetUtcNow()) is not null);
        await a.Resolve("unlimited").WriteAsync(0, default);
        Assert.False(monitored.IsOn);
        setup.Stations[1].Resources[0].MaxEinschaltdauer = 4;
        if (sharedEnable) Assert.Throws<StationSetupException>(setup.ValidateSafety);
        else setup.ValidateSafety();
        setup.Stations[1].Resources[0].MaxEinschaltdauer = 3;
        setup.ValidateSafety();
        pool.Reset();
    }

    [Theory]
    [InlineData(false, "L1", null, false)]
    [InlineData(true, "L1", null, false)]
    [InlineData(true, "L2", null, true)]
    [InlineData(false, "L1", "L1=2;L2=1", true)]
    public async Task Generator_start_reports_only_channels_enabled_by_transferred_curve(bool monitorBoth, string selected, string? map, bool secondEnabled)
    {
        await using var lab = new SimulatedLab();
        var setup = Setup(false);
        var device = setup.Devices[0];
        device.Adapter = Keysight33500Generator.AdapterName;
        device.Model = "33522B";
        device.Resource = lab.Generator.Resource;
        setup.Stations.RemoveAt(1);
        if (map is not null) device.Options = new() { ["Kurvenkanäle"] = map };
        var station = setup.Stations[0];
        station.Resources = [
            new() { Name = "curve", Device = "d", Channel = "ARB" },
            new() { Name = "first", Device = "d", Channel = "CH1:OUT", MaxEinschaltdauer = monitorBoth ? 3 : null },
            new() { Name = "second", Device = "d", Channel = "CH2:OUT", MaxEinschaltdauer = 3 }
        ];
        var clock = new Clock();
        var pool = new DevicePool { Outputs = new(clock) };
        var project = new TestProject(Test(Group("loop")));
        var registry = StationHardware.Build(setup, "A", project, pool);
        var first = pool.Outputs.Find("d", "CH1:OUT");
        var second = pool.Outputs.Find("d", "CH2:OUT")!;
        var curve = new OutputCurve("c", 1000, null, [new(selected, "V", [1d, 2d])]);
        var work = new StepDefinition("curve", "curve", new DelegateAction(async ctx =>
        {
            await ctx.CurveOutputAsync("curve", CurveCommand.Load, curve);
            await ctx.CurveOutputAsync("curve", CurveCommand.Transfer, null);
            Assert.False(pool.Outputs.HasActive);
            await ctx.CurveOutputAsync("curve", CurveCommand.Start, null);
            Assert.Equal(secondEnabled, second.IsOn);
            if (first is not null) Assert.Equal(!secondEnabled, first.IsOn);
            Assert.Equal(secondEnabled, lab.Bench.Generator[1].On);
            clock.Advance(3);
            Assert.Equal(monitorBoth || secondEnabled, pool.Outputs.HasExpired);
            await ctx.CurveOutputAsync("curve", CurveCommand.Stop, null);
            Assert.False(pool.Outputs.HasActive);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(work)), new() { Hardware = registry });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("curve")).Rating);
        pool.Reset();
    }

    [Theory]
    [InlineData("L1", null, true, false, false)]
    [InlineData("L2", null, true, false, false)]
    [InlineData("L1", "L1=Dev1/ao1;L2=Dev1/ao0", false, false, false)]
    [InlineData("L1", "L1=Dev1/ao1;L2=Dev1/ao0", false, true, true)]
    [InlineData("L2", null, false, true, false)]
    public async Task Daqmx_curve_start_shares_selected_physical_output_timers(string selected, string? map,
        bool monitorFirst, bool monitorGroup, bool alreadyOn)
    {
        var clock = new Clock();
        var setup = Setup(false);
        setup.Stations.RemoveAt(1);
        var config = setup.Devices[0];
        config.Adapter = DaqmxDevice.AdapterName;
        config.Model = "USB-6211";
        config.Resource = "Dev1";
        if (map is not null) config.Options = new() { ["Kurvenkanäle"] = map };
        setup.Stations[0].Resources = [
            new() { Name = "curve", Device = "d", Channel = "AO", MaxEinschaltdauer = monitorGroup ? 3 : null },
            new() { Name = "first", Device = "d", Channel = "Dev1/ao0", MaxEinschaltdauer = monitorFirst ? 3 : null },
            new() { Name = "second", Device = "d", Channel = "Dev1/ao1", MaxEinschaltdauer = 3 }
        ];
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        var simulator = new SimulatedDaqmxApi(false);
        using var driver = new DaqmxDevice("Dev1", simulator, new InstrumentOptions(config.Options));
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", driver);
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        var first = coordinator.Pool.Outputs.Find("d", "DEV1/AO0");
        var second = coordinator.Pool.Outputs.Find("d", "DEV1/AO1")!;
        var group = coordinator.Pool.Outputs.Find("d", "AO");
        var secondSelected = map is not null || selected == "L2";
        if (alreadyOn)
        {
            await registry.Resolve("second").WriteAsync(1, default);
            clock.Advance(1);
        }
        var curve = new OutputCurve("c", 1000, null, [new(selected, "V", [1d, 2d])]);
        var work = new StepDefinition("curve", "curve", new DelegateAction(async ctx =>
        {
            await ctx.CurveOutputAsync("curve", CurveCommand.Load, curve);
            await ctx.CurveOutputAsync("curve", CurveCommand.Transfer, null);
            Assert.Equal(alreadyOn, coordinator.Pool.Outputs.HasActive);
            await ctx.CurveOutputAsync("curve", CurveCommand.Start, null);
            Assert.Equal(secondSelected, second.IsOn);
            if (first is not null) Assert.Equal(!secondSelected, first.IsOn);
            if (group is not null) Assert.True(group.IsOn);
            if (alreadyOn) Assert.Equal(1, second.Snapshot()!.Elapsed.TotalSeconds);
            clock.Advance(3);
            Assert.True(coordinator.Pool.Outputs.HasExpired);
            await ctx.CurveOutputAsync("curve", CurveCommand.Stop, null);
            // DAQmx stop can leave the last voltage on the physical channel.
            Assert.Equal(secondSelected, second.IsOn);
            if (first is not null) Assert.Equal(!secondSelected, first.IsOn);
            if (group is not null) Assert.False(group.IsOn);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(work)), new() { Hardware = registry });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("curve")).Rating);
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.False(coordinator.Pool.Outputs.HasActive);
    }

    [Theory]
    [InlineData("L1", null)]
    [InlineData("L2", "L1=Dev1/ao1;L2=Dev1/ao0")]
    public async Task Daqmx_replica_tracks_waveform_with_only_a_physical_channel_limit(string selected, string? map)
    {
        var clock = new Clock();
        var setup = new StationSetup
        {
            Devices = [new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1",
                Options = map is null ? null : new() { ["Kurvenkanäle"] = map } }],
            Stations = [new() { Name = "A", Resources = [
                new() { Name = "curve", Device = "daq", Channel = "AO" },
                new() { Name = "physical", Device = "daq", Channel = "Dev1/ao0", MaxEinschaltdauer = 3 }
            ] }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager(), outputTimeProvider: clock);
        // Use the same driver as the catalog replica, with a private simulator to isolate parallel tests.
        using var driver = new DaqmxDevice("Dev1", new SimulatedDaqmxApi(false), new InstrumentOptions(setup.Devices[0].Options));
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("daq", driver);
        var registry = coordinator.BuildRegistry("A", new TestProject(Test(Group("loop"))));
        var output = Assert.Single(coordinator.Pool.Outputs.Channels);
        Assert.Null(coordinator.Pool.Outputs.Find("daq", "AO"));
        var curve = new OutputCurve("c", 1000, null, [new(selected, "V", [1d, 2d])]);
        var work = new StepDefinition("curve", "curve", new DelegateAction(async ctx =>
        {
            await ctx.CurveOutputAsync("curve", CurveCommand.Load, curve);
            await ctx.CurveOutputAsync("curve", CurveCommand.Transfer, null);
            Assert.False(output.IsOn);
            await ctx.CurveOutputAsync("curve", CurveCommand.Start, null);
            Assert.True(output.IsOn);
            clock.Advance(3);
            Assert.NotNull(new OutputOnWatchdogRule(coordinator.Pool.Outputs).Evaluate([], clock.GetUtcNow()));
            await ctx.CurveOutputAsync("curve", CurveCommand.Stop, null);
            Assert.True(output.IsOn);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(work)), new() { Hardware = registry });
        await run.RunAsync().Within();
        Assert.Equal(ResultRating.Pass, Assert.Single(run.Steps("curve")).Rating);
        Assert.Empty(await coordinator.SafeStateAsync("A"));
        Assert.False(output.IsOn);
    }
}