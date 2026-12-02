using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class StartupSafetyTests
{
    [Fact]
    public async Task Startup_creates_unused_real_devices_and_turns_outputs_off_before_enabling_start()
    {
        await using var lab = new SimulatedLab();
        lab.Bench.AcOn = true;
        lab.Bench.DcOn[0] = true;
        var setup = Setup(lab.AcSource.Resource);
        setup.Devices.Add(new DeviceConfig { Id = "unused", Name = "Unbenutztes Netzgerät", Adapter = KeysightE36300Supply.AdapterName, Model = "E36312A", Resource = lab.Supply.Resource });
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        coordinator.BeginStartupSafety();
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var station = new StationViewModel("A", () => project, coordinator.Resources, coordinator: coordinator);
        Assert.False(station.CanStart);
        Assert.NotNull(coordinator.TryBeginRun("A", project.Definition));
        Assert.Throws<InvalidOperationException>(() => coordinator.Replace(setup.Clone()));
        Assert.Empty(coordinator.Pool.Adapters);
        var result = await coordinator.InitializeSafeStateAsync(project);
        station.RefreshStartupSafety();
        Assert.Empty(result["A"]);
        Assert.Equal(2, coordinator.Pool.Adapters.Count);
        Assert.False(lab.Bench.AcOn);
        Assert.False(lab.Bench.DcOn[0]);
        Assert.True(station.CanStart);
        Assert.Contains("bestätigt", station.StartupSafetyStatus);
        coordinator.Pool.Reset();
    }

    [Fact]
    public async Task Startup_failure_is_station_specific_requires_reason_and_keeps_real_ratings_unchanged()
    {
        await using var lab = new SimulatedLab();
        lab.Bench.AcOn = true;
        var setup = Setup(lab.AcSource.Resource);
        setup.Devices.Add(new DeviceConfig { Id = "bad", Name = "Nicht erreichbar", Adapter = KeysightAc6800Source.AdapterName, Model = "AC6802B", Resource = "INVALID" });
        setup.Stations.Add(new StationConfig { Name = "B", Resources = [new ResourceAssignment { Name = "OUT", Device = "bad", Channel = "OUT" }] });
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        coordinator.BeginStartupSafety();
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var a = new StationViewModel("A", () => project, coordinator.Resources, coordinator: coordinator);
        var b = new StationViewModel("B", () => project, coordinator.Resources, currentUser: () => "Werker 17", coordinator: coordinator);
        string? recorded = null;
        coordinator.StartupAcknowledged += text => recorded = text;
        var result = await coordinator.InitializeSafeStateAsync(project);
        a.RefreshStartupSafety(2); b.RefreshStartupSafety(2);
        Assert.Empty(result["A"]);
        Assert.Contains("Nicht erreichbar", Assert.Single(result["B"]));
        Assert.False(lab.Bench.AcOn);
        Assert.True(a.CanStart);
        Assert.False(b.CanStart);
        Assert.Contains("vorheriger Abbruch oder Absturz", b.StartupSafetyText);
        Assert.False(b.AcknowledgeStartupCommand.CanExecute(null));
        Assert.False(coordinator.AcknowledgeStartup("B", "Werker", " "));
        b.StartupReason = "Gerät getrennt und Ausgang manuell geprüft";
        b.AcknowledgeStartupCommand.Execute(null);
        Assert.True(b.CanStart);
        Assert.Contains("Werker 17", recorded);
        Assert.Contains("manuell geprüft", recorded);
        Assert.Contains("keine Abschaltbestätigung", b.StartupSafetyStatus);
        Assert.Contains(b.Protocol, row => row.Text == "Startquittierung");
        var recreated = new StationViewModel("B", () => project, coordinator.Resources, coordinator: coordinator);
        Assert.True(recreated.CanStart);
        Assert.Equal(ResultRating.NResult, b.DutRating);
        coordinator.Pool.Reset();
    }

    [Fact]
    public async Task Timed_out_startup_work_remains_quarantined_even_after_acknowledgement()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = new StationCoordinator(Setup("fixture"), new ResourceManager());
        var adapter = new PendingAdapter(release.Task);
        SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices").Add("ac", adapter);
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        try
        {
            var first = coordinator.InitializeSafeStateAsync(project);
            Assert.Same(first, coordinator.InitializeSafeStateAsync(project));
            Assert.Contains("Zeitlimit", Assert.Single((await first)["A"]));
            Assert.True(coordinator.AcknowledgeStartup("A", "Werker", "Anlage geprüft"));
            Assert.NotNull(coordinator.TryBeginRun("A", project.Definition));
            Assert.Throws<StationSetupException>(() => coordinator.Pool.Get(coordinator.Setup, "A", "ac"));
            release.SetResult();
            var timeout = System.Diagnostics.Stopwatch.StartNew();
            while (coordinator.TryBeginRun("A", project.Definition) is not null)
            {
                Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(2));
                await Task.Delay(10);
            }
            coordinator.EndRun("A");
        }
        finally { release.TrySetResult(); }
    }

    private sealed class PendingAdapter(Task pending) : IHardwareAdapter, ISafeStateAdapter
    {
        public string Name => "Pending";
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SafeStateAsync(CancellationToken cancellationToken) => pending;
    }

    private static StationSetup Setup(string address) => new()
    {
        Devices = [new DeviceConfig { Id = "ac", Name = "AC-Quelle", Adapter = KeysightAc6800Source.AdapterName, Model = "AC6802B", Resource = address, Shared = true }],
        Stations = [new StationConfig { Name = "A", Resources = [new ResourceAssignment { Name = "OUT", Device = "ac", Channel = "OUT" }] }]
    };
}
