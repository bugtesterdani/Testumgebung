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
        }
        try
        {
            var panel = new RunTraceStatusPanel { DataContext = station };
            var owner = Sta.ShowHost(panel);
            owner.DataContext = shell;
            try
            {
                RunTraceViewerWindow.Open(null, station.LastTraceFile);
                RunTraceViewerWindow.Open(owner, Path.Combine(directory.FullName, "missing.jsonl"));
                Assert.True(station.CanOpenLastTrace);
                var button = Assert.Single(Assert.IsType<StackPanel>(panel.Content).Children.OfType<Button>());
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitTraceUi(dispatcher, () => owner.OwnedWindows.OfType<RunTraceViewerWindow>().Any());
                var viewer = Assert.Single(owner.OwnedWindows.OfType<RunTraceViewerWindow>());
                WaitTraceUi(dispatcher, () => viewer.DataContext is RunTraceViewerViewModel { Busy: false, Rows: not null });
                Assert.NotNull(Assert.IsType<RunTraceViewerViewModel>(viewer.DataContext).Rows);
                var copy = Descendants(viewer).OfType<Button>().First(item => Equals(item.Content, "Auswahl kopieren"));
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // empty selection: no clipboard write
                VerifyTraceNavigation(viewer, shell, dispatcher);
                shell.Logout();
                WaitTraceUi(dispatcher, () => !viewer.IsVisible);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                RunTraceViewerWindow.Open(owner, station.LastTraceFile);
                Assert.Empty(owner.OwnedWindows.OfType<RunTraceViewerWindow>());
                var resultView = new ResultsView { DataContext = shell };
                var resultButton = new Button { DataContext = new ResultDocumentViewModel(new Testumgebung.Persistence.Results.ResultRun { RunId = "no-trace" }) };
                typeof(ResultsView).GetMethod("OpenTrace_Click", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(resultView, [resultButton, new RoutedEventArgs(Button.ClickEvent)]);
            }
            finally { owner.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void VerifyTraceNavigation(RunTraceViewerWindow viewer, ShellViewModel shell, Dispatcher dispatcher)
    {
        var grid = (DataGrid)viewer.FindName("RowsGrid");
        var entry = grid.Items.OfType<Testumgebung.Persistence.Results.TraceRow>().First(row => row.Node == "trace-wait");
        grid.ScrollIntoView(entry); viewer.UpdateLayout(); Sta.Flush(dispatcher);
        var container = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(entry));
        var args = RightMouse(container);
        typeof(RunTraceViewerWindow).GetMethod("OnTraceMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(viewer, [grid, args]);
        Assert.True(args.Handled);
        var menu = Assert.IsType<ContextMenu>(container.ContextMenu);
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Zeile kopieren"));
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Ablaufpfad kopieren"));
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Im Ablaufeditor anzeigen")).Command!.Execute(null);
        menu.IsOpen = false; Sta.Flush(dispatcher);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Equal("trace-wait", shell.Editor.SelectedNode?.Id);
        viewer.WindowState = WindowState.Normal; Sta.Flush(dispatcher);
        shell.Page = ShellPage.Results;
        var twice = DoubleMouse(container);
        typeof(RunTraceViewerWindow).GetMethod("OnTraceMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(viewer, [grid, twice]);
        Assert.True(twice.Handled);
        Assert.Equal(ShellPage.Editor, shell.Page);
        Assert.Equal("trace-wait", shell.Editor.SelectedNode?.Id);
        VerifyGeneralTraceRow(viewer, shell, grid, dispatcher);
    }

    private static void VerifyGeneralTraceRow(RunTraceViewerWindow viewer, ShellViewModel shell, DataGrid grid, Dispatcher dispatcher)
    {
        viewer.WindowState = WindowState.Normal; Sta.Flush(dispatcher);
        var entry = grid.Items.OfType<Testumgebung.Persistence.Results.TraceRow>().First(row => row.Json.Contains("\"node\": null", StringComparison.Ordinal));
        Assert.Empty(entry.Node);
        grid.ScrollIntoView(entry); viewer.UpdateLayout(); Sta.Flush(dispatcher);
        var container = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(entry));
        shell.Page = ShellPage.Results;
        var handle = typeof(RunTraceViewerWindow).GetMethod("OnTraceMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var right = RightMouse(container);
        handle.Invoke(viewer, [grid, right]);
        Assert.True(right.Handled);
        var menu = Assert.IsType<ContextMenu>(container.ContextMenu);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Im Ablaufeditor anzeigen"));
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Zeile kopieren"));
        menu.IsOpen = false; Sta.Flush(dispatcher);
        var twice = DoubleMouse(container);
        handle.Invoke(viewer, [grid, twice]);
        Assert.False(twice.Handled);
        Assert.Equal(ShellPage.Results, shell.Page);
        Assert.Equal(WindowState.Normal, viewer.WindowState);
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
