using System.Collections.Concurrent;
using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class HardwareHeartbeatTests
{
    private static HardwareWatchdogOptions Options(bool feedback = false) => new()
    {
        Aktiv = true, Halbperiode = 20, Abfallzeit = 150,
        Herzschlag = [new("daq", "Dev1/port1/line0")],
        Rueckmeldung = feedback ? new("daq", "Dev1/port0/line0") : null
    };

    [Fact]
    public async Task Disabled_creates_no_thread_or_binding()
    {
        var heartbeat = new HardwareHeartbeat(new(), () => throw new InvalidOperationException("must not bind"),
            () => false, _ => throw new InvalidOperationException(), _ => { });
        Assert.True(await heartbeat.Start());
        Assert.True(heartbeat.Finished);
        heartbeat.Stop();
        var coordinator = new StationCoordinator(StationSetup.Default(new TestProject(Test(Group("loop"))), 1), new ResourceManager());
        Assert.Null(coordinator.TryBeginRun(coordinator.Setup.Stations[0].Name, Test(Group("loop"))));
    }

    [Fact]
    public async Task Daqmx_edges_stop_on_unhealthy_software_and_zero_is_attempted()
    {
        using var driver = new DaqmxDevice("Dev1", new SimulatedDaqmxApi(false));
        var levels = new ConcurrentQueue<bool>();
        var healthy = 1;
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var heartbeat = new HardwareHeartbeat(Options(), () => new([level =>
        {
            driver.WriteAsync("Dev1/port1/line0", level ? 1 : 0, default).GetAwaiter().GetResult();
            levels.Enqueue(level);
        }], null), () => Volatile.Read(ref healthy) != 0, message => failed.TrySetResult(message), _ => { });
        try
        {
            Assert.True(await heartbeat.Start().WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(SpinWait.SpinUntil(() => levels.Count >= 3, TimeSpan.FromSeconds(2)));
            Assert.True(heartbeat.Ready);
            Volatile.Write(ref healthy, 0);
            Assert.Contains("nicht gesund", await failed.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            heartbeat.Stop();
            Assert.False(heartbeat.Ready);
            Assert.False(levels.Last());
            var count = levels.Count;
            await Task.Delay(100);
            Assert.Equal(count, levels.Count);
        }
        finally { heartbeat.Stop(); }
    }

    [Fact]
    public async Task Write_failure_stops_all_edges_and_reports_once()
    {
        var attempts = 0; var faults = new ConcurrentQueue<string>();
        var heartbeat = new HardwareHeartbeat(Options(), () => new([_ =>
        {
            Interlocked.Increment(ref attempts);
            throw new IOException("DO Fehler");
        }], null), () => true, faults.Enqueue, _ => { });
        Assert.False(await heartbeat.Start().WaitAsync(TimeSpan.FromSeconds(3)));
        heartbeat.Stop();
        Assert.Single(faults);
        Assert.Contains("DO Fehler", faults.Single());
        Assert.Equal(2, attempts); // failed pulse and best-effort zero
        Assert.False(heartbeat.Ready);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Selftest_requires_feedback_to_drop_and_recover(bool stuck)
    {
        long last = 0;
        var audit = new ConcurrentQueue<string>();
        var faults = new ConcurrentQueue<string>();
        var heartbeat = new HardwareHeartbeat(Options(true), () => new([_ => Interlocked.Exchange(ref last, Stopwatch.GetTimestamp())],
            () => stuck || (Interlocked.Read(ref last) != 0 && Stopwatch.GetElapsedTime(Interlocked.Read(ref last)) < TimeSpan.FromMilliseconds(80))),
            () => true, faults.Enqueue, audit.Enqueue);
        try
        {
            Assert.Equal(!stuck, await heartbeat.Start().WaitAsync(TimeSpan.FromSeconds(4)));
            Assert.Contains(audit, entry => entry.Contains(stuck ? "nicht bestanden" : "bestanden"));
            Assert.Equal(!stuck, heartbeat.Ready);
            if (stuck) Assert.Single(faults);
        }
        finally { heartbeat.Stop(); }
    }

    [Fact]
    public async Task Unexpected_feedback_drop_trips_and_stop_restart_waits_for_new_instance()
    {
        var ready = 1;
        var levels = new ConcurrentQueue<bool>();
        var fault = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        HardwareHeartbeat Create() => new(Options(true) with { Selbsttest = false },
            () => new([levels.Enqueue], () => Volatile.Read(ref ready) != 0), () => true,
            text => fault.TrySetResult(text), _ => { });
        var heartbeat = Create();
        Assert.True(await heartbeat.Start().WaitAsync(TimeSpan.FromSeconds(3)));
        Volatile.Write(ref ready, 0);
        Assert.Contains("Sicherheitskette abgefallen", await fault.Task.WaitAsync(TimeSpan.FromSeconds(3)));
        heartbeat.Stop();
        Assert.False(levels.Last());
        Volatile.Write(ref ready, 1);
        var restarted = Create();
        try { Assert.True(await restarted.Start().WaitAsync(TimeSpan.FromSeconds(3))); }
        finally { restarted.Stop(); }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("resource")]
    [InlineData("duplicate")]
    [InlineData("analog")]
    [InlineData("feedback-output")]
    [InlineData("period")]
    [InlineData("safe-map")]
    public void Configuration_validates_exclusivity_and_digital_channels(string mode)
    {
        var setup = StationSetup.Default(new TestProject(Test(Group("loop"))), 1);
        setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
        var options = Options(true);
        if (mode == "resource") setup.Stations[0].Resources.Add(new() { Name = "R", Device = "daq", Channel = "Dev1/port1/line0" });
        if (mode == "duplicate") options.Herzschlag.Add(options.Herzschlag[0]);
        if (mode == "analog") options = options with { Herzschlag = [new("daq", "Dev1/ao0")] };
        if (mode == "feedback-output") options = options with { Rueckmeldung = new("daq", "Dev1/port1/line1") };
        if (mode == "period") options = options with { Halbperiode = 19 };
        if (mode == "safe-map") setup.Devices.Last().Options = new() { ["Sichere Ausgänge"] = "Dev1/port1/line0=0" };
        setup.Sicherheit.HardwareWatchdog = options;
        using var device = new DaqmxDevice("Dev1", new SimulatedDaqmxApi(false));
        void Validate() { options.Validate(setup); options.ValidateChannels(_ => device.Channels); }
        if (mode == "valid") Validate();
        else Assert.Throws<ArgumentException>(Validate);
    }

    [Fact]
    public void Configured_start_is_blocked_until_heartbeat_ready()
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = StationSetup.Default(project, 1);
        setup.Sicherheit.HardwareWatchdog = Options(true);
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var station = setup.Stations[0].Name;
        Assert.Contains("Hardware-Watchdog", coordinator.TryBeginRun(station, project.Definition));
        coordinator.HardwareWatchdogRefusal = () => "Kette nicht bereit";
        Assert.Equal("Kette nicht bereit", coordinator.TryBeginRun(station, project.Definition));
        coordinator.HardwareWatchdogRefusal = () => null;
        Assert.Null(coordinator.TryBeginRun(station, project.Definition));
    }

    [Fact]
    public async Task Shell_emergency_stops_heartbeat_and_acknowledgement_restarts_it()
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = StationSetup.Default(project, 1);
        setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
        setup.Sicherheit.HardwareWatchdog = Options();
        setup.Sicherheit.Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var simulator = new SimulatedDaqmxApi(false);
        using var driver = new DaqmxDevice("Dev1", simulator);
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("daq", driver);
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, stations: coordinator);
        shell.StartSafetyWatchdog();
        try
        {
            var startup = shell.InitializeHardwareWatchdogAsync();
            await ui.Until(() => startup.IsCompleted, "Herzschlag bereit");
            await startup;
            Assert.Null(coordinator.HardwareWatchdogRefusal!());
            Assert.True(shell.Emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Test")));
            await ui.Until(() => shell.Emergency.Completion?.IsCompleted == true, "Notabschaltung abgeschlossen");
            Assert.Equal(0, simulator.DoValue(0));
            Assert.NotNull(coordinator.HardwareWatchdogRefusal!());
            Assert.True(shell.Emergency.Acknowledge("Werker", "Kette geprüft"));
            await ui.Until(() => coordinator.HardwareWatchdogRefusal!() is null, "Herzschlag nach Quittierung bereit");
        }
        finally
        {
            shell.StopSafetyWatchdog();
            Assert.True(SpinWait.SpinUntil(() => simulator.DoValue(0) == 0, TimeSpan.FromSeconds(2)));
        }
    }

    [Fact]
    public async Task Blocked_heartbeat_is_detected_on_independent_watchdog_even_without_run()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEvent(false);
        var count = 0;
        var heartbeat = new HardwareHeartbeat(Options(), () => new([_ =>
        {
            if (Interlocked.Increment(ref count) == 2) { entered.TrySetResult(); release.WaitOne(); }
        }], null), () => true, _ => { }, _ => { });
        try
        {
            Assert.True(await heartbeat.Start().WaitAsync(TimeSpan.FromSeconds(3)));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(SpinWait.SpinUntil(() => heartbeat.IsOverdue, TimeSpan.FromSeconds(3)));
            Assert.False(heartbeat.Ready);
            var rule = new HardwareHeartbeatWatchdogRule(() => heartbeat);
            Assert.True(rule.MonitorWhenIdle);
            Assert.Contains("Herzschlag-Zeitlimit", rule.Evaluate([], DateTimeOffset.UtcNow)!.Message);
            heartbeat.RequestStop();
        }
        finally { release.Set(); heartbeat.Stop(); }
    }

    [Fact]
    public void Editor_requires_admin_and_audits_valid_configuration()
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = StationSetup.Default(project, 1);
        setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var allowed = false; var audit = new List<string>();
        var page = new StationsViewModel(coordinator, new EditorViewModel(project), null, new QueueDispatcher(),
            () => false, canManage: () => allowed);
        page.ShutdownAudited += (_, action, _) => audit.Add(action);
        page.HardwareWatchdogActive = true;
        Assert.False(page.HardwareWatchdogActive);
        allowed = true;
        page.HardwareWatchdogActive = true;
        page.HardwareWatchdogOutputs = "daq=Dev1/ao0";
        page.Save();
        Assert.True(page.HasError);
        Assert.False(coordinator.Setup.Sicherheit.HardwareWatchdog.Aktiv);
        page.HardwareWatchdogOutputs = "daq=Dev1/port1/line0";
        page.HardwareWatchdogFeedback = "daq=Dev1/port0/line0";
        page.HardwareWatchdogHalfPeriod = "100";
        page.HardwareWatchdogDropTime = "200";
        page.HardwareWatchdogSelfTest = false;
        page.HardwareWatchdogReadyLevel = false;
        page.Save();
        Assert.False(page.HasError, page.Error);
        Assert.True(coordinator.Setup.Sicherheit.HardwareWatchdog.Aktiv);
        Assert.Equal(100, coordinator.Setup.Sicherheit.HardwareWatchdog.Halbperiode);
        Assert.Equal(200, coordinator.Setup.Sicherheit.HardwareWatchdog.Abfallzeit);
        Assert.False(coordinator.Setup.Sicherheit.HardwareWatchdog.Selbsttest);
        Assert.False(coordinator.Setup.Sicherheit.HardwareWatchdog.BereitPegel);
        Assert.Contains("Hardware-Watchdog geändert", audit);
    }

    [Fact]
    public async Task Failing_feedback_selftest_latches_pc_emergency_and_blocks_every_station()
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = StationSetup.Default(project, 2);
        setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
        setup.Sicherheit.HardwareWatchdog = Options(true) with { Rueckmeldung = new("daq", "Dev1/port0/line1") };
        setup.Sicherheit.Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var simulator = new SimulatedDaqmxApi(false);
        using var driver = new DaqmxDevice("Dev1", simulator);
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("daq", driver);
        coordinator.BeginStartupSafety();
        Assert.True(coordinator.HardwareWatchdogSafetyBlocked);
        await coordinator.InitializeSafeStateAsync();
        Assert.False(coordinator.HardwareWatchdogSafetyBlocked);
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, stations: coordinator);
        shell.StartSafetyWatchdog();
        try
        {
            var startup = shell.InitializeHardwareWatchdogAsync();
            await ui.Until(() => startup.IsCompleted && shell.Emergency.Completion?.IsCompleted == true, "Selbsttest fehlgeschlagen");
            await startup;
            Assert.True(shell.Emergency.IsActive);
            Assert.Contains("nicht bereit", shell.Emergency.Cause!.Message);
            Assert.Equal(0, simulator.DoValue(0));
            foreach (var station in setup.Stations)
                Assert.Contains("Notabschaltung", coordinator.TryBeginRun(station.Name, project.Definition));
        }
        finally { shell.StopSafetyWatchdog(); }
    }

    [Fact]
    public void Optional_configuration_round_trips_and_old_configuration_remains_disabled()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tu-heartbeat-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new StationSetupStore(Path.Combine(directory, "stations.json"));
            Directory.CreateDirectory(directory);
            File.WriteAllText(store.Path, "{\"format\":1,\"sicherheit\":{}}");
            Assert.False(store.Load()!.Sicherheit.HardwareWatchdog.Aktiv);
            var setup = StationSetup.Default(new TestProject(Test(Group("loop"))), 1);
            setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
            setup.Sicherheit.HardwareWatchdog = Options(true);
            store.Save(setup);
            var restored = store.Load()!.Sicherheit.HardwareWatchdog;
            Assert.True(restored.Aktiv);
            Assert.Equal(20, restored.Halbperiode);
            Assert.Equal("Dev1/port1/line0", Assert.Single(restored.Herzschlag).Kanal);
            Assert.Equal("Dev1/port0/line0", restored.Rueckmeldung!.Kanal);
            setup.Stations[0].Resources.Add(new() { Name = "R", Device = "daq", Channel = "Dev1/port1/line0" });
            Assert.Throws<StationSetupException>(() => store.Save(setup));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("save")]
    [InlineData("active-output")]
    [InlineData("emergency")]
    public async Task Failed_configuration_replacement_restores_retained_heartbeat_unless_emergency(string failure)
    {
        var project = new TestProject(Test(Group("loop")));
        var setup = StationSetup.Default(project, 1);
        setup.Devices.Add(new() { Id = "daq", Name = "DAQ", Adapter = InstrumentCatalog.DaqmxReplica, Resource = "Dev1" });
        setup.Sicherheit.HardwareWatchdog = Options();
        setup.Sicherheit.Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var simulator = new SimulatedDaqmxApi(false);
        using var driver = new DaqmxDevice("Dev1", simulator);
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("daq", driver);
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, stations: coordinator);
        shell.StartSafetyWatchdog();
        try
        {
            var startup = shell.InitializeHardwareWatchdogAsync();
            await ui.Until(() => startup.IsCompleted, "Herzschlag bereit");
            await startup;
            Assert.Null(coordinator.HardwareWatchdogRefusal!());
            var candidate = setup.Clone();
            candidate.Sicherheit.HardwareWatchdog = new();
            var notified = 0;
            var changed = 0;
            coordinator.SetupReplaceFailed += () => notified++;
            coordinator.SetupChanged += () => changed++;
            if (failure == "active-output")
            {
                coordinator.Pool.Outputs.Register("daq", "DEV1/AO0", setup.Stations[0].Name, "R", 60, null).Written("", "", 1);
                Assert.Throws<InvalidOperationException>(() => coordinator.Replace(candidate));
            }
            else
            {
                var error = new IOException("Datei nicht schreibbar");
                Assert.Same(error, Assert.Throws<IOException>(() => coordinator.Replace(candidate, () =>
                {
                    if (failure == "emergency")
                        shell.Emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Notabschaltung beim Speichern"));
                    throw error;
                })));
            }
            Assert.Same(setup, coordinator.Setup);
            Assert.Same(driver, coordinator.Pool.Adapters["daq"]);
            Assert.Equal(1, notified);
            Assert.Equal(0, changed);
            if (failure == "emergency")
            {
                await ui.Until(() => shell.Emergency.Completion?.IsCompleted == true, "Notabschaltung abgeschlossen");
                Assert.NotNull(coordinator.HardwareWatchdogRefusal!());
                Assert.Equal(0, simulator.DoValue(0));
            }
            else
            {
                await ui.Until(() => coordinator.HardwareWatchdogRefusal!() is null, "Alter Herzschlag wieder bereit");
                Assert.Null(coordinator.TryBeginRun(setup.Stations[0].Name, project.Definition));
                coordinator.EndRun(setup.Stations[0].Name);
            }
        }
        finally
        {
            coordinator.Pool.Outputs.ConfirmSafe("daq");
            shell.StopSafetyWatchdog();
        }
    }

    [Theory]
    [InlineData(InstrumentCatalog.DaqmxReplica, "Dev1", "Dev1,cDAQ1Mod1", "Dev1/port1/line0", "DEV1/PORT1/LINE0", true)]
    [InlineData(DaqmxDevice.AdapterName, "Dev1,cDAQ1Mod1", "Dev1", "Dev1/port1/line0", "Dev1/port1/line0", true)]
    [InlineData(InstrumentCatalog.DaqmxReplica, "Dev1", "Dev1,cDAQ1Mod1", "Dev1/port1/line0", "Dev1/port1/line1", false)]
    [InlineData(DaqmxDevice.AdapterName, "Dev1", "Dev2", "Dev1/port1/line0", "Dev2/port1/line0", false)]
    [InlineData(DaqModels.LabJack, "470010001", "470010001", "DIO0", "dio0", true)]
    [InlineData(DaqModels.RedLab, "01ABCDEF", "01abcdef", "DIO0", "DIO0", true)]
    [InlineData(DaqModels.LabJack, "470010001", "470010002", "DIO0", "DIO0", false)]
    [InlineData(DaqModels.RedLab, "01ABCDEF", "01ABCDEF", "DIO0", "DIO1", false)]
    public void Safe_output_mappings_on_physical_aliases_cannot_overwrite_heartbeat(string adapter, string resource,
        string aliasResource, string channel, string mappedChannel, bool conflict)
    {
        var setup = StationSetup.Default(new TestProject(Test(Group("loop"))), 1);
        setup.Devices.Add(new() { Id = "heartbeat", Name = "Herzschlag", Adapter = adapter, Resource = resource });
        setup.Devices.Add(new() { Id = "alias", Name = "Anderer Prüfplatz", Adapter = adapter, Resource = aliasResource,
            Options = new() { ["Sichere Ausgänge"] = mappedChannel + "=0" } });
        setup.Sicherheit.HardwareWatchdog = new() { Aktiv = true, Herzschlag = [new("heartbeat", channel)] };
        if (conflict)
        {
            var error = Assert.Throws<StationSetupException>(setup.ValidateSafety);
            Assert.Contains("Sichere Ausgänge", error.Message);
            Assert.Contains("alias", error.Message);
        }
        else setup.ValidateSafety();
    }
}
