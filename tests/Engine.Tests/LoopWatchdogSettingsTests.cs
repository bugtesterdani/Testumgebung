using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class LoopWatchdogSettingsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(1000000)]
    public void Group_override_roundtrips_and_default_does_not_change_project_or_release_identity(int? own)
    {
        var group = Group("group");
        var project = new TestProject(Test(Group("loop").Add(group)));
        var serializer = new ProjectSerializer();
        var legacy = serializer.Serialize(project);
        var manifest = ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Manifest;
        Assert.DoesNotContain("loopWatchdogRounds", legacy);
        group.LoopWatchdogRounds = own;
        var json = serializer.Serialize(project);
        var copy = serializer.Deserialize(json);
        Assert.Equal(own, Assert.IsType<GroupDefinition>(copy.Definition.Find("group")).LoopWatchdogRounds);
        Assert.Equal(json, serializer.Serialize(copy));
        Assert.Empty(ReleasePackage.Open(ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Bytes).Problems);
        if (own is null)
        {
            Assert.Equal(legacy, json);
            Assert.Equal(manifest.Entries, ReleasePackage.Build(project, "test", DateTimeOffset.UnixEpoch).Manifest.Entries);
            Assert.Empty(ProjectDiff.Compare(project, copy));
        }
        else Assert.Contains(ProjectDiff.Compare(serializer.Deserialize(legacy), copy), d => d.Detail.StartsWith("Schleifenwächter:", StringComparison.Ordinal));
        group.LoopWatchdogRounds = null;
        Assert.Equal(legacy, serializer.Serialize(project));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    [InlineData(9)]
    [InlineData(1000001)]
    public void Invalid_limits_are_rejected_without_silent_fallback(int number)
    {
        Assert.Throws<ArgumentException>(() => new LoopWatchdogOptions(Runden: number).Validate());
        var group = Group("group"); group.LoopWatchdogRounds = number;
        Assert.Contains(Test(Group("loop").Add(group)).Validate(), d => d.Contains("Schleifenwächter", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => new TestRun(Test(Group("loop")), new TestRunOptions { LoopWatchdog = new(Runden: number) }));
    }

    [Fact]
    public void Group_editor_off_custom_invalid_and_default_are_explicit()
    {
        var group = Group("group");
        var editor = new EditorViewModel(new TestProject(Test(Group("loop").Add(group))));
        editor.SelectedNode = editor.FindNode("group");
        var page = Assert.IsType<GroupPropertiesViewModel>(editor.Properties);
        Assert.Equal("Standard", page.WatchdogMode);
        Assert.Equal(new[] { "Standard", "Aus", "Eigene Rundenzahl" }, GroupPropertiesViewModel.WatchdogModes);
        page.WatchdogMode = "Aus"; Assert.Equal(0, group.LoopWatchdogRounds); Assert.Equal("Aus", page.WatchdogMode);
        page.WatchdogMode = "Eigene Rundenzahl";
        Assert.True(page.ShowWatchdogRounds); Assert.Equal("1000", page.WatchdogRounds);
        page.WatchdogRounds = "25"; Assert.Equal(25, group.LoopWatchdogRounds); Assert.Null(page.WatchdogError);
        page.WatchdogRounds = "0"; Assert.NotNull(page.WatchdogError); Assert.Equal("Eigene Rundenzahl", page.WatchdogMode);
        page.WatchdogRounds = ""; Assert.Equal("", page.WatchdogRounds); Assert.NotNull(page.WatchdogError);
        page.WatchdogMode = "Standard"; Assert.Null(group.LoopWatchdogRounds); Assert.Null(page.WatchdogError);
        Assert.False(page.ShowWatchdogRounds);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Pc_settings_save_only_with_manage_permission_and_idle_stations(bool manage, bool running)
    {
        var folder = Path.Combine(Path.GetTempPath(), "tu-watchdog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var project = new TestProject(Test(Group("loop")));
            var setup = StationSetup.Default(project, 1);
            var coordinator = new StationCoordinator(setup, new ResourceManager());
            var store = new StationSetupStore(Path.Combine(folder, "stations.json"));
            var page = new StationsViewModel(coordinator, new EditorViewModel(project), store, new QueueDispatcher(), () => running, canManage: () => manage);
            Assert.True(page.WatchdogEnabled); Assert.Equal("1000", page.WatchdogRounds);
            page.WatchdogEnabled = false; page.WatchdogRounds = "25"; page.WatchdogReaction = LoopWatchdogReaction.Warnung;
            Assert.Equal(LoopWatchdogReaction.Warnung, page.WatchdogReaction);
            Assert.Equal(2, StationsViewModel.WatchdogReactions.Count);
            page.Save();
            if (manage && !running)
            {
                Assert.False(coordinator.Setup.Sicherheit.Schleifenwaechter.Aktiv);
                Assert.Equal(new(false, 25, LoopWatchdogReaction.Warnung), store.Load()!.Sicherheit.Schleifenwaechter);
                Assert.Contains("schleifenwaechter", File.ReadAllText(store.Path));
                page.WatchdogRounds = "bad"; Assert.Equal("bad", page.WatchdogRounds);
                page.Save(); Assert.True(page.HasConfigErrors);
                Assert.Equal(25, store.Load()!.Sicherheit.Schleifenwaechter.Runden);
                page.DiscardCommand.Execute(null); Assert.Equal("25", page.WatchdogRounds);
                page.RestoreSuggestionCommand.Execute(null);
                Assert.False(page.WatchdogEnabled); Assert.Equal("25", page.WatchdogRounds);
            }
            else
            {
                Assert.False(store.Exists);
                Assert.True(coordinator.Setup.Sicherheit.Schleifenwaechter.Aktiv);
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"sicherheit\":null}", false)]
    [InlineData("{\"sicherheit\":{\"schleifenwaechter\":null}}", false)]
    [InlineData("{\"sicherheit\":{\"schleifenwaechter\":{\"runden\":9}}}", false)]
    [InlineData("{\"sicherheit\":{\"schleifenwaechter\":{\"reaktion\":\"unknown\"}}}", false)]
    public void Old_pc_config_gets_safe_defaults_and_corrupt_safety_config_is_rejected(string json, bool valid)
    {
        var folder = Path.Combine(Path.GetTempPath(), "tu-watchdog-load-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "stations.json"); File.WriteAllText(path, json);
            var store = new StationSetupStore(path);
            if (valid) Assert.Equal(new LoopWatchdogOptions(), store.Load()!.Sicherheit.Schleifenwaechter);
            else Assert.Throws<StationSetupException>(() => store.Load());
        }
        finally { Directory.Delete(folder, true); }
        Assert.Throws<ArgumentException>(() => new LoopWatchdogOptions(Reaktion: (LoopWatchdogReaction)99).Validate());
    }

    [Fact]
    public async Task Station_execution_uses_pc_limit_instead_of_engine_default()
    {
        var loop = Group("loop"); loop.Repetition = Repetition.Endless;
        var project = new TestProject(Test(loop));
        var setup = StationSetup.Default(project, ["Test"]);
        setup.Sicherheit.Schleifenwaechter = new(Runden: 12);
        var resources = new ResourceManager();
        var coordinator = new StationCoordinator(setup, resources);
        var ui = new QueueDispatcher();
        var station = new StationViewModel("Test", () => project, resources, ui, clock: new VirtualClock(), coordinator: coordinator);
        await station.StartAsync().WaitAsync(TimeSpan.FromSeconds(10)); ui.Pump();
        Assert.NotNull(station.Run);
        Assert.Equal(12, station.Run.GroupResult("loop").Iterations);
        Assert.Equal(ResultRating.Error, station.LastStatus!.Value.Rating);
    }
}
