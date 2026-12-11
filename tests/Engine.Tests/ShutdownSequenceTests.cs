using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Domain.Storage;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Programs;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class ShutdownSequenceTests
{
    private sealed class Device : IHardwareAdapter, ISafeStateAdapter
    {
        public string Name => "Fixture";
        public double Value = 10;
        public int SafeCalls;
        public Action? OnSafe;
        public Action<double>? OnWrite;
        public Func<double>? OnRead;
        public ChannelCapabilities GetCapabilities(string channel) => new("V", -100, 100);
        public Task<double> ReadAsync(string channel, CancellationToken token) => Task.FromResult(OnRead?.Invoke() ?? Value);
        public Task WriteAsync(string channel, double value, CancellationToken token) { OnWrite?.Invoke(value); Value = value; return Task.CompletedTask; }
        public Task SafeStateAsync(CancellationToken token) { Interlocked.Increment(ref SafeCalls); OnSafe?.Invoke(); Value = 0; return Task.CompletedTask; }
    }
    private static ShutdownStep Step(ShutdownStepKind kind, int group = 0, double budget = 0.3)
        => new() { Art = kind, Gruppe = group, Zeitbudget = budget, Ressource = "R", Geraet = "d", Wert = 5, Intervall = 0.01 };

    [Fact]
    public async Task Emergency_sequence_preserves_pooled_simulation_outputs_and_resets_standalone_simulation()
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Setzen), Step(ShutdownStepKind.Pruefen, 1));
        var setup = coordinator.Setup;
        setup.Devices[0].Adapter = StationSetup.SimulationAdapter;
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Clear();
        setup.Stations[0].Abschaltsequenz!.Schritte[1].Bedingung = "=";
        var pooled = Assert.IsType<SimulationAdapter>(coordinator.Pool.Get(setup, "A", "d"));
        var standalone = new SimulationAdapter();
        await standalone.WriteAsync("OUT", 9, default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var definition = Kit.Test(Kit.Group("loop").Add(new StepDefinition("hang", "hang",
            new Testumgebung.Engine.Blocks.DelegateAction(async _ => { entered.SetResult(); await release.Task; return StepOutcome.Pass(); }))));
        var run = new TestRun(definition, new()
        {
            StationName = "A", EmergencyRegistry = coordinator.EmergencyRuns, EmergencyStop = setup.Sicherheit.Notabschaltung,
            Hardware = new HardwareRegistry().Bind("R", pooled, "OUT").Bind("standalone", standalone, "OUT"),
        });
        var running = run.RunAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
            emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Fixture"));
            Assert.Empty((await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4))).Problems);
            Assert.Equal(5d, pooled.GetOutput("OUT"));
            Assert.DoesNotContain(pooled.OutputLog, line => line.Contains("Sicherer Zustand"));
            Assert.Equal(0d, standalone.GetOutput("OUT"));
            Assert.Equal(ResultRating.Error, (await running).Rating);
        }
        finally { release.TrySetResult(); }
    }
    private static (StationCoordinator Coordinator, Device Device) Fixture(params ShutdownStep[] steps)
    {
        var setup = new StationSetup
        {
            Sicherheit = new() { Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 20, GnadenfristProzesse = 0 } },
            Devices = [new() { Id = "d", Name = "Quelle", Adapter = KeysightAc6800Source.AdapterName, Model = "AC6802B", Resource = "INVALID", Shared = true }],
            Stations = [new() { Name = "A", Resources = [new() { Name = "R", Device = "d", Channel = "OUT", RequiresLock = true }],
                Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte = steps.ToList() } }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var device = new Device();
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("d", device);
        return (coordinator, device);
    }

    [Theory]
    [InlineData("startup")]
    [InlineData("closing")]
    [InlineData("emergency")]
    public async Task Global_shutdown_does_not_reset_shared_hardware_owned_by_another_stations_sequence(string mode)
    {
        var (coordinator, shared) = Fixture(Step(ShutdownStepKind.Setzen), Step(ShutdownStepKind.Pruefen, 1));
        var setup = coordinator.Setup;
        setup.Stations[0].Abschaltsequenz!.Schritte[1].Bedingung = "=";
        setup.Devices.Add(new() { Id = "other", Name = "Andere Quelle", Shared = true, Adapter = KeysightAc6800Source.AdapterName, Model = "AC6802B", Resource = "INVALID" });
        setup.Stations.Add(new() { Name = "B", Resources = [new() { Name = "R", Device = "d", Channel = "OUT" }, new() { Name = "S", Device = "other", Channel = "OUT" }] });
        var other = new Device();
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("other", other);
        switch (mode)
        {
            case "startup": Assert.All((await coordinator.InitializeSafeStateAsync()).Values, problems => Assert.Empty(problems)); break;
            case "closing": Assert.Empty(await coordinator.SafeStateAllAsync()); break;
            default: Assert.Empty(coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(3))); break;
        }
        Assert.Equal(5d, shared.Value);
        Assert.Equal(0, shared.SafeCalls);
        Assert.Equal(1, other.SafeCalls);
        Assert.Equal(0d, other.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Groups_run_in_order_with_parallel_sources_then_discharge_and_measured_confirmation(bool emergency)
    {
        using var sources = new CountdownEvent(2);
        var calls = new ConcurrentQueue<string>();
        var reads = 0;
        var (coordinator, first) = Fixture(Step(ShutdownStepKind.GeraetSicher), Step(ShutdownStepKind.GeraetSicher),
            Step(ShutdownStepKind.Setzen, 1), Step(ShutdownStepKind.WartenBis, 2));
        var station = coordinator.Setup.Stations[0];
        coordinator.Setup.Devices.Add(new() { Id = "second", Name = "Quelle 2" });
        station.Resources.Add(new() { Name = "S", Device = "second", Channel = "OUT" });
        station.Abschaltsequenz!.Schritte[1].Geraet = "second";
        var second = new Device();
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("A/second", second);
        void TurnOff() { calls.Enqueue("off"); sources.Signal(); Assert.True(sources.Wait(TimeSpan.FromSeconds(1))); }
        first.OnSafe = TurnOff; second.OnSafe = TurnOff;
        first.OnWrite = _ => { Assert.Equal(emergency, HardwareExecution.IsEmergency); Assert.True(sources.IsSet); calls.Enqueue("discharge"); };
        first.OnRead = () => { Assert.Equal("discharge", calls.Last()); return Interlocked.Increment(ref reads) == 1 ? 10 : 4; };
        var results = new List<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Add;
        var problems = emergency ? coordinator.SafeStateStationEmergency("A", TimeSpan.FromSeconds(3)) : await coordinator.SafeStateAsync("A");
        Assert.Empty(problems); Assert.Equal(new[] { "off", "off", "discharge" }, calls);
        Assert.Equal(4, results.Count); Assert.All(results, result => Assert.True(result.Confirmed));
        Assert.Equal(4d, results.Last().Messwert);
        Assert.Equal(1, first.SafeCalls); Assert.Equal(1, second.SafeCalls);
    }

    [Fact]
    public async Task Waiting_timeout_records_last_measurement_runs_next_group_and_latches_until_reasoned_acknowledgement()
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.WartenBis, budget: 0.06), Step(ShutdownStepKind.Setzen, 1));
        var results = new List<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Add;
        var problems = await coordinator.SafeStateAsync("A");
        Assert.Single(problems); Assert.Equal(ShutdownStepStatus.Zeitlimit, results[0].Status); Assert.Equal(10d, results[0].Messwert);
        Assert.Equal(5d, device.Value); Assert.NotNull(coordinator.TryBeginRun("A", Kit.Test(Kit.Group("loop"))));
        Assert.False(coordinator.AcknowledgeStartup("A", "", "physisch geprüft"));
        Assert.False(coordinator.AcknowledgeStartup("A", "Werker", " "));
        string? audit = null; coordinator.StartupAcknowledged += text => audit = text;
        Assert.True(coordinator.AcknowledgeStartup("A", "Werker 17", "physisch geprüft"));
        Assert.Contains("physisch geprüft", audit); Assert.Contains("Abschaltzustand", audit);
        Assert.Null(coordinator.TryBeginRun("A", Kit.Test(Kit.Group("loop")))); coordinator.EndRun("A");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ignored_token_and_synchronous_hang_do_not_block_later_groups(bool emergency)
    {
        using var release = new ManualResetEventSlim();
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.GeraetSicher, budget: 0.06), Step(ShutdownStepKind.Setzen, 1));
        device.OnSafe = () => release.Wait();
        var watch = Stopwatch.StartNew();
        try
        {
            var problems = emergency ? coordinator.SafeStateStationEmergency("A", TimeSpan.FromSeconds(1)) : await coordinator.SafeStateAsync("A");
            Assert.Single(problems); Assert.Equal(5d, device.Value); Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
            if (!emergency)
            {
                Assert.True(coordinator.AcknowledgeStartup("A", "Werker", "getrennt"));
                Assert.Contains("Abschaltauftrag", coordinator.TryBeginRun("A", Kit.Test(Kit.Group("loop"))));
            }
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Shared_hardware_is_skipped_during_another_run_but_always_addressed_in_emergency()
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.GeraetSicher));
        coordinator.Setup.Stations.Add(new() { Name = "B", Resources = [new() { Name = "R", Device = "d", Channel = "OUT", RequiresLock = true }] });
        Assert.Null(coordinator.TryBeginRun("B", Kit.Test(Kit.Group("loop"))));
        var results = new List<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Add;
        Assert.Empty(await coordinator.SafeStateAsync("A")); Assert.Equal(0, device.SafeCalls);
        Assert.Equal(ShutdownStepStatus.Uebersprungen, Assert.Single(results).Status);
        Assert.Empty(coordinator.SafeStateStationEmergency("A", TimeSpan.FromSeconds(1))); Assert.Equal(1, device.SafeCalls);
        coordinator.EndRun("B");
    }

    [Fact]
    public async Task Running_shutdown_blocks_both_its_station_and_new_users_of_shared_hardware()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.GeraetSicher, budget: 2));
        coordinator.Setup.Stations.Add(new() { Name = "B", Resources = [new() { Name = "R", Device = "d", Channel = "OUT" }] });
        device.OnSafe = () => { entered.Set(); release.Wait(); };
        var stopping = coordinator.SafeStateAsync("A");
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(1)));
            Assert.Contains("Abschaltsequenz läuft", coordinator.TryBeginRun("A", Kit.Test(Kit.Group("loop"))));
            Assert.Contains("gemeinsamen Gerät", coordinator.TryBeginRun("B", Kit.Test(Kit.Group("loop"))));
            release.Set(); Assert.Empty(await stopping);
            Assert.Null(coordinator.TryBeginRun("B", Kit.Test(Kit.Group("loop")))); coordinator.EndRun("B");
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invalid_runtime_sequence_does_not_skip_the_enabled_final_safety_net(bool emergency)
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.Pruefen));
        var sequence = coordinator.Setup.Stations[0].Abschaltsequenz!;
        sequence.AbschliessendAlleGeraete = true; sequence.Schritte[0].Ressource = "missing";
        var problems = emergency ? coordinator.SafeStateStationEmergency("A", TimeSpan.FromSeconds(2)) : await coordinator.SafeStateAsync("A");
        Assert.NotEmpty(problems); Assert.Equal(1, device.SafeCalls); Assert.Equal(0d, device.Value);
    }

    [Fact]
    public async Task Normal_waiting_step_cannot_resume_hardware_access_after_pc_emergency_fence()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.WartenBis, budget: 2));
        var reads = 0;
        device.OnRead = () => { Interlocked.Increment(ref reads); entered.Set(); release.Wait(); return 10; };
        var stopping = coordinator.SafeStateAsync("A");
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(1)));
            coordinator.BeginEmergency(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Fence"));
            release.Set(); Assert.NotEmpty(await stopping.WaitAsync(TimeSpan.FromSeconds(1))); Assert.Equal(1, reads);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Emergency_action_triggers_pc_shutdown_once_and_emergency_failures_do_not_retrigger_it()
    {
        var failing = Step(ShutdownStepKind.GeraetSicher); failing.BeiFehler = ShutdownFailureAction.Notabschaltung;
        var (coordinator, device) = Fixture(failing);
        device.OnSafe = () => throw new CommunicationException("Entladung fehlt");
        var requested = 0;
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        coordinator.ShutdownEmergencyRequested += cause => { Interlocked.Increment(ref requested); emergency.Trigger(cause); };
        Assert.Single(await coordinator.SafeStateAsync("A"));
        var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(1, requested); Assert.Equal(EmergencyTrigger.Watchdog, result.Cause.Trigger);
        Assert.Contains("Abschaltsequenz A", result.Cause.Message); Assert.Equal(3, device.SafeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escalated_shutdown_stores_the_result_only_after_both_emergency_rounds_including_exception_completion(bool exception)
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var step = Step(ShutdownStepKind.GeraetSicher, budget: 5); step.BeiFehler = ShutdownFailureAction.Notabschaltung;
        var (coordinator, device) = Fixture(step);
        var attempts = 0;
        device.OnSafe = () =>
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Normaler Abschaltversuch fehlgeschlagen");
            entered.Set(); release.Wait();
        };
        var normalEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.SafetyChanged += _ => normalEnded.TrySetResult();
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        coordinator.ShutdownEmergencyRequested += cause => emergency.Trigger(cause);
        var dut = new GroupDefinition("dut", "Prüfling") { IsDutRun = true };
        var project = new TestProject(Kit.Test(dut));
        var pipeline = new ResultPipeline(null, null);
        var received = new ConcurrentQueue<ResultRun>(); pipeline.RunReceived += received.Enqueue;
        var station = new StationViewModel("A", () => project, coordinator.Resources, coordinator: coordinator, results: pipeline);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(StationViewModel).GetMethod("AttachEmergency", flags)!.Invoke(station, [emergency]);
        using var pump = new EngineEventPump(new Testumgebung.Presentation.Mvvm.ImmediateDispatcher(), _ => { });
        Task completion;
        if (exception)
        {
            var result = new ResultRun { RunId = "fault-fixture", Station = "A", Rating = ResultRating.Pass };
            typeof(StationViewModel).GetMethod("BufferShutdownResult", flags)!.Invoke(station, [result, new StorageResolver(project.Definition)]);
            completion = (Task)typeof(StationViewModel).GetMethod("CompletePreparedRunAsync", flags)!.Invoke(station,
                [Task.FromException<RunStatus>(new IOException("Laufabschluss fehlgeschlagen")), new TestRun(project.Definition), pump, null])!;
        }
        else completion = station.StartAsync();
        try
        {
            await normalEnded.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(1)));
            Assert.False(emergency.Completion!.IsCompleted);
            Assert.False(completion.IsCompleted); Assert.Empty(received);
            release.Set();
            await emergency.Completion.WaitAsync(TimeSpan.FromSeconds(3));
            await completion.WaitAsync(TimeSpan.FromSeconds(3));
            await station.WaitForCompletionAsync();
            var stored = ResultFile.Read(ResultFile.ToBytes(Assert.Single(received))).Run;
            var diagnostics = stored.Events.Where(item => item.Kind == ResultEventKind.Diagnostic && item.Path == "Abschaltsequenz").ToArray();
            Assert.Equal(3, diagnostics.Length);
            Assert.Equal(2, diagnostics.Count(item => item.Message!.Contains("Bestaetigt", StringComparison.Ordinal)));
            Assert.Equal(3, attempts);
        }
        finally { release.Set(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Buffered_result_keeps_its_original_release_provenance_after_station_activates_another_release(bool released, bool source)
    {
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var pipeline = new ResultPipeline(null, null);
        var received = new List<ResultRun>(); pipeline.RunReceived += received.Add;
        var station = new StationViewModel("A", () => project, new ResourceManager(), results: pipeline);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var active = typeof(StationViewModel).GetProperty(nameof(StationViewModel.ActiveRelease))!;
        SourceVersion Version(string suffix) => new(new ProgramSource("program", project.Definition.Name, "Git",
            "https://example.invalid/program.git", "line-" + suffix, "program.tproj.json"), "revision-" + suffix, "repository-" + suffix, "project-hash-" + suffix);
        var original = new ReleaseInfo("release-A", project.Definition.Name, "1.0", ReleaseState.Released,
            "package-hash-A", 1, "developer", DateTimeOffset.UtcNow, Source: source ? Version("A") : null);
        active.SetValue(station, released ? original : null);
        var result = new ResultRun { RunId = "previous-dut", TestVersion = "1.0", Rating = ResultRating.Pass };
        typeof(StationViewModel).GetMethod("BufferShutdownResult", flags)!.Invoke(station, [result, new StorageResolver(project.Definition)]);
        Assert.Empty(received);
        active.SetValue(station, original with { ReleaseId = "release-B", Version = "2.0", PackageSha256 = "package-hash-B", Source = Version("B") });
        typeof(StationViewModel).GetMethod("FlushShutdownResult", flags)!.Invoke(station, null);
        await station.WaitForCompletionAsync();
        var stored = ResultFile.Read(ResultFile.ToBytes(Assert.Single(received))).Run;
        Assert.Equal("1.0", stored.TestVersion);
        Assert.DoesNotContain("release-B", stored.Application); Assert.DoesNotContain("package-hash-B", stored.Application);
        Assert.DoesNotContain("revision-B", stored.Application); Assert.DoesNotContain("repository-B", stored.Application); Assert.DoesNotContain("line-B", stored.Application);
        if (!released) Assert.Equal("Testumgebung", stored.Application);
        else
        {
            Assert.Contains("Release-ID=release-A", stored.Application); Assert.Contains("Paket-SHA256=package-hash-A", stored.Application);
            if (source)
            {
                Assert.Contains("Git=revision-A", stored.Application); Assert.Contains("Repository=repository-A", stored.Application); Assert.Contains("Linie=line-A", stored.Application);
            }
            else Assert.DoesNotContain("Repository=", stored.Application);
        }
    }

    [Fact]
    public async Task Pc_shutdown_runs_all_station_sequences_twice_and_keeps_unassigned_adapter_safety_net()
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.Setzen));
        var b = new StationConfig { Name = "B", Resources = [new() { Name = "R", Device = "d", Channel = "OUT" }], Abschaltsequenz = new() { AbschliessendAlleGeraete = false, Schritte = [Step(ShutdownStepKind.Pruefen)] } };
        b.Abschaltsequenz.Schritte[0].Bedingung = ">="; b.Abschaltsequenz.Schritte[0].Wert = 0;
        coordinator.Setup.Stations.Add(b);
        coordinator.Setup.Devices.Add(new() { Id = "unused", Name = "Unbenutzt" });
        var unused = new Device(); SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("unused", unused);
        var results = new ConcurrentQueue<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Enqueue;
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "zwei Plätze"));
        var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Empty(result.Problems); Assert.Equal(2, results.Count(item => item.Station == "A")); Assert.Equal(2, results.Count(item => item.Station == "B"));
        Assert.Equal(2, unused.SafeCalls); Assert.Equal(0, device.SafeCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_and_normal_application_shutdown_use_sequences_and_optional_final_safety_net(bool finalSafety)
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.Setzen), Step(ShutdownStepKind.Pruefen, 1));
        var sequence = coordinator.Setup.Stations[0].Abschaltsequenz!;
        sequence.AbschliessendAlleGeraete = finalSafety;
        sequence.Schritte[1].Bedingung = "=";
        Assert.Empty((await coordinator.InitializeSafeStateAsync())["A"]);
        Assert.Equal(finalSafety ? 1 : 0, device.SafeCalls);
        Assert.Equal(finalSafety ? 0d : 5d, device.Value);
        Assert.Empty(await coordinator.SafeStateAllAsync()); Assert.Equal(finalSafety ? 2 : 0, device.SafeCalls);
    }

    [Theory]
    [InlineData("<", 4, true)] [InlineData("<", 5, false)]
    [InlineData("<=", 5, true)] [InlineData("<=", 6, false)]
    [InlineData(">", 6, true)] [InlineData(">", 5, false)]
    [InlineData(">=", 5, true)] [InlineData(">=", 4, false)]
    [InlineData("=", 5.1, true)] [InlineData("=", 6, false)]
    public async Task Measured_conditions_are_immediate_and_include_tolerance(string condition, double value, bool expected)
    {
        var step = Step(ShutdownStepKind.Pruefen); step.Bedingung = condition; step.Toleranz = 0.2;
        var (coordinator, device) = Fixture(step); device.Value = value;
        var results = new List<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Add;
        var problems = await coordinator.SafeStateAsync("A");
        Assert.Equal(expected, problems.Count == 0); Assert.Equal(value, Assert.Single(results).Messwert);
    }

    [Fact]
    public async Task Wait_cancellation_nonfinite_read_and_subscriber_failure_are_bounded_and_do_not_stop_later_steps()
    {
        var wait = Step(ShutdownStepKind.Warten); wait.Dauer = 0.01;
        var (coordinator, device) = Fixture(wait, Step(ShutdownStepKind.Pruefen, 1), Step(ShutdownStepKind.Setzen, 2));
        device.OnRead = () => double.NaN;
        var results = new List<ShutdownStepResult>();
        coordinator.ShutdownStepCompleted += _ => throw new IOException("Protokoll defekt");
        coordinator.ShutdownStepCompleted += results.Add;
        Assert.NotEmpty(await coordinator.SafeStateAsync("A"));
        var invalid = Assert.Single(results, result => result.Step.Art == ShutdownStepKind.Pruefen);
        Assert.Null(invalid.Messwert); Assert.Contains("NaN", invalid.Message);
        Assert.Equal(5d, device.Value);
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        Assert.NotEmpty(await coordinator.SafeStateAsync("A", canceled.Token));
    }

    [Fact]
    public void Budget_and_json_roundtrip_include_groups_net_and_string_kinds()
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Warten), Step(ShutdownStepKind.Setzen, 1));
        var setup = coordinator.Setup; var sequence = setup.Stations[0].Abschaltsequenz!;
        var clone = setup.Clone(); Assert.Equal(ShutdownStepKind.Setzen, clone.Stations[0].Abschaltsequenz!.Schritte[1].Art);
        Assert.False(clone.Stations[0].Abschaltsequenz!.AbschliessendAlleGeraete);
        sequence.Schritte[0].Zeitbudget = 10; sequence.AbschliessendAlleGeraete = true;
        Assert.Contains("Gesamtbudget", Assert.Throws<StationSetupException>(setup.ValidateSafety).Message);
        sequence.Schritte[0].Zeitbudget = 1; setup.ValidateSafety();
    }

    [Theory]
    [InlineData(0, 1, 10d, 24)]
    [InlineData(20, 1, 10d, 37)]
    [InlineData(2, 5, 0.2d, 14)]
    public void Budget_validation_reserves_preparation_process_overlap_and_two_complete_rounds(int grace, int deviceBudget, double stepBudget, int minimum)
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Warten, budget: stepBudget));
        var setup = coordinator.Setup;
        setup.Sicherheit.Notabschaltung = setup.Sicherheit.Notabschaltung with
        { JeGeraet = deviceBudget, GnadenfristProzesse = grace, Gesamtbudget = minimum - 1 };
        var error = Assert.Throws<StationSetupException>(setup.ValidateSafety);
        Assert.Contains("Vorbereitung und Prozessbeendigung", error.Message);
        Assert.Contains($"mindestens {minimum} s", error.Message);
        setup.Sicherheit.Notabschaltung = setup.Sicherheit.Notabschaltung with { Gesamtbudget = minimum };
        setup.ValidateSafety();
    }

    [Theory]
    [InlineData("budget")] [InlineData("kind")] [InlineData("action")] [InlineData("resource")]
    [InlineData("device")] [InlineData("condition")] [InlineData("tolerance")] [InlineData("value")]
    [InlineData("interval")] [InlineData("duration")] [InlineData("null-step")] [InlineData("null-list")]
    public void Invalid_sequences_are_rejected_before_save(string invalid)
    {
        var step = Step(ShutdownStepKind.Pruefen); var (coordinator, _) = Fixture(step);
        switch (invalid)
        {
            case "budget": step.Zeitbudget = double.NaN; break;
            case "kind": step.Art = (ShutdownStepKind)99; break;
            case "action": step.BeiFehler = (ShutdownFailureAction)99; break;
            case "resource": step.Ressource = "missing"; break;
            case "device": step.Art = ShutdownStepKind.GeraetSicher; step.Geraet = "missing"; break;
            case "condition": step.Bedingung = "!="; break;
            case "tolerance": step.Toleranz = -1; break;
            case "value": step.Wert = double.PositiveInfinity; break;
            case "interval": step.Art = ShutdownStepKind.WartenBis; step.Intervall = 0; break;
            case "duration": step.Art = ShutdownStepKind.Warten; step.Dauer = 10; break;
            case "null-step": coordinator.Setup.Stations[0].Abschaltsequenz!.Schritte = [null!]; break;
            case "null-list": coordinator.Setup.Stations[0].Abschaltsequenz!.Schritte = null!; break;
        }
        Assert.Throws<StationSetupException>(coordinator.Setup.ValidateSafety);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Normal_run_diagnostics_reach_results_and_failed_shutdown_reuses_the_operator_acknowledgement_ui(bool sequence)
    {
        var (coordinator, device) = Fixture(Step(ShutdownStepKind.Pruefen));
        if (!sequence) { coordinator.Setup.Stations[0].Abschaltsequenz = null; device.OnSafe = () => throw new IOException("Ausgang nicht bestätigt"); }
        var dut = new GroupDefinition("dut", "Prüfling") { IsDutRun = true };
        var project = new TestProject(Kit.Test(dut));
        var pipeline = new ResultPipeline(null, null); ResultRun? recorded = null; pipeline.RunReceived += result => recorded = result;
        var station = new StationViewModel("A", () => project, coordinator.Resources, coordinator: coordinator, results: pipeline, currentUser: () => "Werker 17");
        await station.StartAsync(); await station.WaitForCompletionAsync();
        Assert.NotNull(recorded);
        var stored = ResultFile.Read(ResultFile.ToBytes(recorded)).Run;
        Assert.Contains(stored.Events, item => item.Kind == ResultEventKind.Diagnostic && item.Path == "Abschaltsequenz" && (!sequence || item.Value is double));
        Assert.False(station.CanStart); Assert.Contains("gesperrt", station.Hint);
        station.StartupReason = "physisch geprüft"; station.AcknowledgeStartupCommand.Execute(null); Assert.True(station.CanStart);
        Assert.Contains(station.Protocol, entry => entry.Text == "Abschaltsequenz");
        Assert.Equal(10d, device.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_adapters_are_created_for_shutdown_and_constructor_failure_remains_retryable(bool failed)
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Setzen), Step(ShutdownStepKind.Pruefen, 1));
        var pool = SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices");
        pool.Clear();
        var device = coordinator.Setup.Devices[0]; device.Adapter = failed ? "Unknown" : StationSetup.SimulationAdapter;
        coordinator.Setup.Stations[0].Abschaltsequenz!.Schritte[1].Bedingung = "=";
        var problems = await coordinator.SafeStateAsync("A");
        if (failed)
        {
            Assert.NotEmpty(problems); Assert.Empty(pool);
            device.Adapter = StationSetup.SimulationAdapter;
            Assert.Empty(await coordinator.SafeStateAsync("A"));
            Assert.True(coordinator.AcknowledgeStartup("A", "Werker", "Gerätezuordnung korrigiert"));
        }
        else Assert.Empty(problems);
        Assert.Equal(5d, await Assert.IsType<SimulationAdapter>(pool["d"]).ReadAsync("OUT", default));
    }

    [Fact]
    public async Task Startup_device_construction_quarantine_prevents_a_second_adapter_and_zero_emergency_budget_is_reported()
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.GeraetSicher));
        var pool = SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices"); pool.Clear();
        var pending = SafeStateIsolationTests.Field<Dictionary<string, int>>(coordinator.Pool, "_shutdowns"); pending["d"] = 1;
        Assert.Contains("Geräteaufbau", Assert.Single(await coordinator.SafeStateAsync("A"))); Assert.Empty(pool); Assert.Equal(1, pending["d"]);
        var results = new List<ShutdownStepResult>(); coordinator.ShutdownStepCompleted += results.Add;
        Assert.NotEmpty(coordinator.SafeStateStationEmergency("A", TimeSpan.Zero));
        Assert.Equal(ShutdownStepStatus.Zeitlimit, Assert.Single(results).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.SafeStateAllEmergency(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.SafeStateAllEmergency(deviceBudget: TimeSpan.FromSeconds(-1)));
        pending.Clear();
    }

    [Fact]
    public async Task Startup_sequences_can_create_real_devices_without_an_early_unordered_safe_command()
    {
        await using var lab = new SimulatedLab(); lab.Bench.AcOn = true;
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Pruefen, budget: 2), Step(ShutdownStepKind.GeraetSicher, 1, 2));
        var check = coordinator.Setup.Stations[0].Abschaltsequenz!.Schritte[0]; check.Bedingung = "="; check.Wert = 1;
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Clear();
        coordinator.Setup.Devices[0].Resource = lab.AcSource.Resource;
        Assert.Empty((await coordinator.InitializeSafeStateAsync())["A"]);
        Assert.False(lab.Bench.AcOn); Assert.IsType<KeysightAc6800Source>(coordinator.Pool.Adapters["d"]);
        coordinator.Pool.Reset();
    }

    [Fact]
    public void Saving_preserves_an_existing_file_on_invalid_budget_and_parallel_groups_use_their_maximum()
    {
        var (coordinator, _) = Fixture(Step(ShutdownStepKind.Warten), Step(ShutdownStepKind.Setzen));
        var sequence = coordinator.Setup.Stations[0].Abschaltsequenz!;
        foreach (var step in sequence.Schritte) step.Zeitbudget = 6;
        sequence.AbschliessendAlleGeraete = true;
        coordinator.Setup.ValidateSafety();
        var directory = Path.Combine(Path.GetTempPath(), "shutdown-config-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StationSetupStore(Path.Combine(directory, "stations.json")); store.Save(coordinator.Setup);
            var text = File.ReadAllText(store.Path); Assert.Contains("\"art\": \"Setzen\"", text); Assert.NotNull(store.Load()!.Stations[0].Abschaltsequenz);
            sequence.Schritte[1].Gruppe = 1;
            Assert.Throws<StationSetupException>(() => store.Save(coordinator.Setup)); Assert.Equal(text, File.ReadAllText(store.Path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
}
