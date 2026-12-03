using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Programs;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Releases;

namespace Testumgebung.Engine.Tests;

public sealed class StartupProductionProfileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delayed_production_package_supplies_safe_commands_before_startup_shutdown(bool catalogAssigned)
    {
        var folder = Path.Combine(Path.GetTempPath(), "tu-startup-profiles-" + Guid.NewGuid().ToString("N"));
        await using var lab = new SimulatedLab();
        var profile = Profile();
        var production = SampleProjects.AcPruefung();
        production.DeviceProfiles.Add(profile);
        var store = new DelayedPackageStore(new FolderReleaseStore(folder));
        var service = new ReleaseService(store);
        var actor = new Actor("fixture", UserRights.Develop | UserRights.Release);
        await using var hub = new ReleaseHub(service);
        try
        {
            var draft = await service.CreateDraftAsync(production, "1", actor);
            await service.ReviewAsync(draft, actor);
            await service.ReleaseAsync((await service.ListAsync()).Single(), actor, true);
            if (catalogAssigned)
            {
                var catalog = new FolderProgramCatalogStore(Path.Combine(folder, "catalog"));
                await catalog.UpgradeAsync();
                await catalog.SaveAsync(ProgramCatalog.Empty with { DefaultReleaseId = (await service.ListAsync()).Single().ReleaseId });
                service.ProgramCatalog = catalog;
            }
            // No ReleaseHub refresh and no editor activation: the fallback still is the initial sample.
            var fallback = SampleProjects.AcPruefung();
            var setup = new StationSetup
            {
                Devices = [new DeviceConfig { Id = "ac", Name = "Produktionsquelle", Adapter = profile.Adapter, Resource = lab.AcSource.Resource }],
                Stations = [new StationConfig { Name = "A", Resources = [new ResourceAssignment { Name = "OUT", Device = "ac", Channel = "OUT" }] }]
            };
            var coordinator = new StationCoordinator(setup, new ResourceManager());
            coordinator.BeginStartupSafety();
            lab.Bench.AcOn = true;
            store.Block = true;
            var errors = new List<Exception>();
            var loading = hub.LoadStartupProfilesAsync(fallback, ["A"], new HashSet<string> { profile.Adapter }, errors.Add, default);
            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(loading.IsCompleted);
            Assert.True(coordinator.StartupPending);
            Assert.True(lab.Bench.AcOn);
            store.Continue.TrySetResult();
            var prepared = await loading;
            var result = await coordinator.InitializeSafeStateAsync(prepared);
            Assert.Empty(errors);
            Assert.Empty(result["A"]);
            // A successful socket write can precede the simulator processing that command.
            using var observed = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (lab.Bench.AcOn) await Task.Delay(10, observed.Token);
            Assert.False(lab.Bench.AcOn);
            Assert.Empty(fallback.DeviceProfiles);
            Assert.Equal(profile.Signature(), Assert.Single(prepared.DeviceProfiles).Signature());
            coordinator.Pool.Reset();
        }
        finally { store.Continue.TrySetResult(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void Conflicting_production_profiles_are_never_selected_arbitrarily()
    {
        var a = SampleProjects.AcPruefung(); a.DeviceProfiles.Add(Profile());
        var b = SampleProjects.AcPruefung(); b.DeviceProfiles.Add(Profile()); b.DeviceProfiles[0].SafeCommands = "DIFFERENT OFF";
        var errors = new List<Exception>();
        var merged = ReleaseHub.MergeStartupProfiles(SampleProjects.AcPruefung(), [a, b], new HashSet<string> { Profile().Adapter }, errors.Add);
        Assert.Empty(merged.DeviceProfiles);
        Assert.Contains("Widersprüchliche", Assert.Single(errors).Message);
    }

    private static CustomDeviceProfile Profile() => new()
    {
        Id = "startup-ac", Name = "Produktionsquelle", Interface = CustomDeviceInterface.LAN,
        SafeCommands = "OUTP OFF", Channels = [new() { Name = "OUT", Unit = "bool", Min = 0, Max = 1, WriteCommand = "OUTP {value}" }]
    };

    private sealed class DelayedPackageStore(IReleaseStore inner) : IReleaseStore
    {
        public bool Block;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => inner.Name;
        public Task<IReadOnlyList<ReleaseInfo>> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);
        public async Task<byte[]> GetPackageAsync(string id, CancellationToken ct = default)
        {
            if (Block) { Entered.TrySetResult(); await Continue.Task.WaitAsync(ct); }
            return await inner.GetPackageAsync(id, ct);
        }
        public Task CreateAsync(ReleaseInfo info, byte[] package, AuditDraft audit, CancellationToken ct = default) => inner.CreateAsync(info, package, audit, ct);
        public Task<bool> TransitionAsync(ReleaseTransition transition, AuditDraft audit, CancellationToken ct = default) => inner.TransitionAsync(transition, audit, ct);
        public Task AppendAuditAsync(AuditDraft audit, CancellationToken ct = default) => inner.AppendAuditAsync(audit, ct);
        public Task<IReadOnlyList<AuditEntry>> ReadAuditAsync(CancellationToken ct = default) => inner.ReadAuditAsync(ct);
    }
}

