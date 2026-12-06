using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence.Stations;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed class SafetyWatchdogTests
{
    [Fact]
    public void ModalDialogContinuesAnsweringInputProbes() => Sta.Run(dispatcher =>
    {
        var trips = new System.Collections.Concurrent.ConcurrentQueue<Testumgebung.Presentation.SafetyWatchdogTrip>();
        using var watchdog = new Testumgebung.Presentation.SafetyWatchdog(new WpfUiDispatcher(dispatcher),
            () => [new("dialog", "A", false, new() { OberflaecheOhneAntwort = 1 })], trips.Enqueue);
        var dialog = new Window { Width = 200, Height = 100, Left = -30000, Top = -30000, ShowInTaskbar = false };
        var close = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        close.Tick += (_, _) => { close.Stop(); dialog.Close(); };
        var started = false;
        dialog.Loaded += (_, _) => dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            // Measure the nested dialog message loop after its cold layout/render startup.
            watchdog.Start(); started = true; close.Start();
        }));
        var deadline = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
        deadline.Tick += (_, _) => dialog.Close();
        deadline.Start();
        try { dialog.ShowDialog(); Assert.True(started); Assert.Empty(trips); }
        finally { close.Stop(); deadline.Stop(); dialog.Close(); }
    });

    [Fact]
    public void NormalPriorityFloodStarvesInputButNotWatchdogAndBannerShowsCause() => Sta.Run(dispatcher =>
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim();
        var directory = Path.Combine(Path.GetTempPath(), "watchdog-ui-" + Guid.NewGuid().ToString("N"));
        var setup = new StationSetup { Stations = [new() { Name = "A" }] };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var step = new StepDefinition("hang", "Messung", new DelegateAction(_ =>
        {
            entered.Set(); release.Wait(); exited.Set(); return Task.FromResult(StepOutcome.Pass());
        }));
        var definition = new TestDefinition("Watchdog", "1", new("init", "Init"), new GroupDefinition("loop", "Loop").Add(step), new("fin", "Ende"));
        var shell = new ShellViewModel(new WpfUiDispatcher(dispatcher), project: new TestProject(definition), stations: coordinator);
        var run = new TestRun(definition, new() { EmergencyRegistry = coordinator.EmergencyRuns, StationName = "A",
            EmergencyStop = new() { OberflaecheOhneAntwort = 1, JeGeraet = 1, GnadenfristProzesse = 0, Gesamtbudget = 3 } });
        var running = run.RunAsync();
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            shell.StartSafetyWatchdog(directory);
            Assert.Throws<InvalidOperationException>(() => { shell.StartSafetyWatchdog(directory); });
            var elapsed = Stopwatch.StartNew();
            var calls = 0;
            void Flood()
            {
                calls++;
                if (!shell.Emergency.IsActive && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Flood);
            }
            dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Flood);
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Assert.True(calls > 100);
            Assert.True(shell.Emergency.IsActive);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(4));
            Assert.Equal(EmergencyTrigger.Watchdog, shell.Emergency.Cause!.Trigger);
            Assert.True(shell.Emergency.Completion!.Wait(TimeSpan.FromSeconds(5)));
            Sta.Flush(dispatcher);
            Assert.Contains("Oberfläche reagiert", shell.SelectedStation.EmergencyText);
            Assert.False(shell.SelectedStation.CanStart);
            Assert.True(running.Wait(TimeSpan.FromSeconds(2)));
            Assert.Single(Directory.GetFiles(directory, "notabschaltung-*.json"));
        }
        finally
        {
            shell.StopSafetyWatchdog();
            release.Set(); Assert.True(exited.Wait(TimeSpan.FromSeconds(3)));
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    });
}
