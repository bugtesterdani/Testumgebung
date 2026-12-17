using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Views;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyRunTraceStatus(Dispatcher dispatcher)
    {
        var directory = Directory.CreateTempSubdirectory("a2-native-");
        var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "trace-wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
        var project = new TestProject(new TestDefinition("Trace UI", "1", new("init", "Init"),
            new GroupDefinition("loop", "Loop").Add(wait), new("end", "End")));
        var shell = new ShellViewModel(project: project, clock: SystemClock.Instance);
        shell.Login();
        Sta.Flush(dispatcher);
        var station = shell.SelectedStation;
        station.TraceDirectory = directory.FullName;
        station.RecordNextRun = true;
        var started = station.StartSimulationAsync();
        try
        {
            WaitTraceUi(dispatcher, () => station.IsRecording && station.IsRunning);
            Assert.False(station.CanArmTrace);
            foreach (var page in new UserControl[] { new OperatorView { DataContext = shell }, new PairedStationPane { DataContext = station } })
            {
                page.Measure(new Size(1280, 900));
                page.Arrange(new Rect(0, 0, 1280, 900));
                page.UpdateLayout();
                Sta.Flush(dispatcher);
                var panel = Descendants(page).OfType<RunTraceStatusPanel>().First();
                var stack = Assert.IsType<StackPanel>(panel.Content);
                var label = Assert.Single(stack.Children.OfType<TextBlock>());
                Assert.Equal("● Aufzeichnung", label.Text);
                Assert.Equal(Visibility.Visible, label.Visibility);
                Assert.Equal(station.ActiveTraceFile, label.ToolTip);
            }
        }
        finally
        {
            station.RequestAbort();
            WaitTraceUi(dispatcher, () => started.IsCompleted && !station.IsRecording);
            directory.Delete(recursive: true);
        }
    }

    private static void WaitTraceUi(Dispatcher dispatcher, Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            Sta.Flush(dispatcher);
            Thread.Sleep(10);
        }
        Assert.True(condition());
    }
}
