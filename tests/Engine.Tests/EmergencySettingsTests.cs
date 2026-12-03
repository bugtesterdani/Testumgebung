using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.ViewModels;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Persistence.Releases;
using Testumgebung.Presentation.Releases;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class EmergencySettingsTests
{
    [Fact]
    public async Task Run_start_snapshot_wins_over_later_pc_changes_and_acknowledgement_is_persisted()
    {
        var path = Path.Combine(Path.GetTempPath(), "tu-emergency-audit-" + Guid.NewGuid().ToString("N"));
        var store = new FolderReleaseStore(path);
        var hub = new ReleaseHub(new ReleaseService(store));
        var project = SampleProjects.AcPruefung();
        var coordinator = new StationCoordinator(StationSetup.Default(project, 1), new ResourceManager());
        var shell = new ShellViewModel(new ImmediateDispatcher(), project: project, releases: hub, stations: coordinator);
        var settings = new EmergencyStopOptions { Gesamtbudget = 3, JeGeraet = 1, GnadenfristProzesse = 0 };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = new TestRun(Test(Group("loop").Add(new StepDefinition("hang", "hang", new DelegateAction(async _ =>
        { entered.TrySetResult(); await release.Task; return StepOutcome.Pass(); })))),
            new() { EmergencyRegistry = coordinator.EmergencyRuns, EmergencyStop = settings });
        var running = run.RunAsync();
        try
        {
            await entered.Task;
            var changed = coordinator.Setup.Clone(); changed.Sicherheit.Notabschaltung = new() { Gesamtbudget = 25 };
            coordinator.Replace(changed);
            shell.Emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Audit-Test"));
            var stopped = await shell.Emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(settings, stopped.Options);
            Assert.True(shell.Emergency.Acknowledge("Werker-17", "Ausgänge geprüft"));
            var deadline = DateTime.UtcNow.AddSeconds(3);
            IReadOnlyList<AuditEntry> audit;
            do { audit = await store.ReadAuditAsync(); if (audit.Count == 0) await Task.Delay(20); }
            while (audit.Count == 0 && DateTime.UtcNow < deadline);
            Assert.Contains(audit, item => item.Action == "Notabschaltung quittiert" && item.Details.Contains("Werker-17") && item.Details.Contains("Ausgänge geprüft"));
            Assert.Null(AuditChain.Verify(audit));
            Assert.Equal(ResultRating.Error, (await running).Rating);
        }
        finally { release.TrySetResult(); if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    [Fact]
    public void Defaults_and_pc_roundtrip_are_independent_of_program_content()
    {
        var project = SampleProjects.AcPruefung();
        var before = new ProjectSerializer().Serialize(project);
        var setup = StationSetup.Default(project, 1);
        Assert.Equal(new EmergencyStopOptions(), setup.Clone().Sicherheit.Notabschaltung);
        setup.Sicherheit.Notabschaltung = new() { Gesamtbudget = 25, JeGeraet = 8, GnadenfristProzesse = 3, AbbruchHoechstdauer = 10 };
        Assert.Equal(setup.Sicherheit.Notabschaltung, setup.Clone().Sicherheit.Notabschaltung);
        Assert.Equal(before, new ProjectSerializer().Serialize(project));
        setup.ValidateSafety();
    }

    [Theory]
    [InlineData(-1, 15, 5, 2)]
    [InlineData(3601, 15, 5, 2)]
    [InlineData(5, 0, 5, 2)]
    [InlineData(5, 15, 0, 2)]
    [InlineData(5, 15, 5, -1)]
    [InlineData(5, 15, 5, 301)]
    [InlineData(5, 10, 5, 2)]
    public void Unsafe_or_invalid_budgets_are_rejected(int ui, int total, int device, int grace)
        => Assert.Throws<ArgumentException>(() => new EmergencyStopOptions
        { OberflaecheOhneAntwort = ui, Gesamtbudget = total, JeGeraet = device, GnadenfristProzesse = grace }.Validate());

    [Fact]
    public void Settings_editor_requires_manage_rights_and_rejects_invalid_values()
    {
        var project = SampleProjects.AcPruefung();
        var coordinator = new StationCoordinator(StationSetup.Default(project, 1), new ResourceManager());
        var manager = false;
        var page = new StationsViewModel(coordinator, new(project), null, new ImmediateDispatcher(), () => false, canManage: () => manager);
        page.EmergencyTimes.Single(row => row.Label.StartsWith("Gesamtbudget", StringComparison.Ordinal)).Value = "25";
        page.Save();
        Assert.Equal(15, coordinator.Setup.Sicherheit.Notabschaltung.Gesamtbudget);
        manager = true;
        page.Save();
        Assert.Null(page.Error);
        Assert.Equal(25, coordinator.Setup.Sicherheit.Notabschaltung.Gesamtbudget);
        page.EmergencyTimes.Single(row => row.Label.StartsWith("Budget je", StringComparison.Ordinal)).Value = "ungültig";
        page.Save();
        Assert.NotNull(page.Error);
        Assert.Equal(5, coordinator.Setup.Sicherheit.Notabschaltung.JeGeraet);
    }

    [Fact]
    public async Task Closing_uses_the_configured_abort_budget()
    {
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statuses = new List<string>();
        var lifecycle = new RuntimeShutdown(() => { }, () => wait.Task, () => Task.FromResult<IReadOnlyList<string>>([]),
            () => Task.CompletedTask, settings: new() { AbbruchHoechstdauer = 1, KarenzNachAbbruch = 0 });
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var stopped = await lifecycle.RunAsync(new TaskCompletionSource().Task, statuses.Add).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(stopped.Incomplete);
        Assert.InRange(elapsed.Elapsed.TotalSeconds, .8, 3);
        Assert.Contains(statuses, status => status.Contains("höchstens 1 s"));
        wait.TrySetResult();
    }
}
