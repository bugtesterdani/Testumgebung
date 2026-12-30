using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Controls;
using Testumgebung.Desktop.Views;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Releases;
using Testumgebung.Persistence.Results;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyAuraRemainingPages(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var shell = window.Shell;
        var visualDifferences = new List<string>();
        var releases = Assert.IsType<ReleasesViewModel>(shell.ReleasesPage);
        var draft = Task.Run(() => shell.Releases!.Service.CreateDraftAsync(SampleProjects.AcPruefung(), "1.0",
            new Actor("aura@fixture", UserRights.Develop)));
        Wait(() => draft.IsCompleted, dispatcher, "Aura: Testentwurf fehlt.");
        var info = draft.GetAwaiter().GetResult();
        var refresh = releases.RefreshAsync();
        Wait(() => refresh.IsCompleted, dispatcher);
        refresh.GetAwaiter().GetResult();
        releases.SelectedProgramName = info.ProjectName;
        Wait(() => releases.Releases.Any(release => release.ReleaseId == info.ReleaseId), dispatcher);
        releases.Selected = releases.Releases.Single(release => release.ReleaseId == info.ReleaseId);
        Wait(() => releases.Package.Count > 0, dispatcher);
        var sourceRefresh = releases.Sources.RefreshAsync();
        Wait(() => sourceRefresh.IsCompleted, dispatcher);
        sourceRefresh.GetAwaiter().GetResult();
        VerifyAuraPage<ReleasesView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Releases, "23-releases",
            [releases.CreateDraftCommand, releases.ReleaseCommand, releases.LoadInEditorCommand]);
        try { VerifyAuraSources(window, dispatcher, activate, deactivate, output, releases.Sources, visualDifferences); }
        catch (Xunit.Sdk.XunitException failure) { visualDifferences.Add("Programmquellen: " + failure.Message); }

        var resultFolder = Assert.IsType<ResultFileStore>(shell.Results.Files).Folder;
        var reportsFolder = Path.Combine(resultFolder, "aura-statistik");
        Directory.CreateDirectory(reportsFolder);
        var resultPaths = WriteAuraResultFixtures(resultFolder, reportsFolder);
        try
        {
            shell.Results.Refresh();
            shell.Results.SelectedFile = Assert.Single(shell.Results.ResultFiles, file => file.Path == resultPaths[0]);
            var document = Assert.IsType<ResultDocumentViewModel>(shell.Results.Document);
            VerifyAuraPage<ResultsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Results, "25-ergebnisse",
                [shell.Results.RefreshCommand, shell.Results.ReportPdfCommand], view =>
                {
                    Assert.Same(document, shell.Results.Document);
                    var grid = Assert.IsType<DataGrid>(view.FindName("AuraResultEventsGrid"));
                    Assert.Same(document.Events, grid.ItemsSource);
                    VerifyAuraReadableTable(view, "ResultEventsGrid", grid, 90);
                    var list = Assert.IsType<ListBox>(view.FindName("ResultFilesList"));
                    var search = Assert.IsType<TextBox>(view.FindName("AuraResultSearch"));
                    search.Text = "kein-treffer-fixture";
                    Sta.Flush(dispatcher);
                    Assert.Same(shell.Results.SelectedFile, Assert.Single(list.Items.OfType<ResultFileInfo>()));
                    Assert.Same(document, shell.Results.Document);
                    VerifyAuraFilteredRefresh(shell.Results, list, dispatcher, resultPaths[0]);

                    search.Text = "SN-002";
                    Sta.Flush(dispatcher);
                    list.SelectedItem = Assert.Single(list.Items.OfType<ResultFileInfo>(), file => file.Path == resultPaths[1]);
                    Sta.Flush(dispatcher);
                    Assert.Equal(resultPaths[1], Assert.Single(list.Items.OfType<ResultFileInfo>()).Path);

                    // Selecting another result updates the exemption, including
                    // when the new query excludes that result and Refresh runs.
                    search.Text = "SN-001";
                    Sta.Flush(dispatcher);
                    VerifyAuraFilteredRefresh(shell.Results, list, dispatcher, resultPaths[1]);
                    list.SelectedItem = Assert.Single(list.Items.OfType<ResultFileInfo>(), file => file.Path == resultPaths[0]);
                    Sta.Flush(dispatcher);
                    Assert.Equal(resultPaths[0], Assert.Single(list.Items.OfType<ResultFileInfo>()).Path);
                    search.Clear();
                    Sta.Flush(dispatcher);
                    Assert.Contains(list.Items.OfType<ResultFileInfo>(), file => file.Path == resultPaths[0]);
                    Assert.Contains(list.Items.OfType<ResultFileInfo>(), file => file.Path == resultPaths[1]);
                });
            // A real deletion must clear the reader, in contrast to the
            // temporary selection reset during Refresh. A directly opened
            // document outside the result list must remain open.
            shell.Results.SelectedFile = Assert.Single(shell.Results.ResultFiles, file => file.Path == resultPaths[0]);
            File.Delete(resultPaths[0]);
            shell.Results.RefreshCommand.Execute(null);
            Sta.Flush(dispatcher);
            Assert.Null(shell.Results.SelectedFile);
            Assert.Null(shell.Results.Document);
            var externalPath = Path.Combine(reportsFolder, Path.GetFileName(resultPaths[0]));
            shell.Results.Open(externalPath);
            var external = Assert.IsType<ResultDocumentViewModel>(shell.Results.Document);
            shell.Results.RefreshCommand.Execute(null);
            Sta.Flush(dispatcher);
            Assert.Same(external, shell.Results.Document);
            shell.Results.Open(null);

            var reports = shell.ReportsPage;
            reports.Folder = reportsFolder;
            var load = reports.LoadAsync();
            Wait(() => load.IsCompleted, dispatcher);
            load.GetAwaiter().GetResult();
            Assert.Equal(2, reports.Statistics!.Runs);
            Assert.Equal(1, Assert.Single(reports.Failures).Runs);
            VerifyAuraPage<ReportsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Reports, "26-statistik",
                [reports.LoadCommand, reports.ApplyCommand, reports.PdfCommand], view =>
                {
                    var bars = Assert.IsType<ItemsControl>(view.FindName("AuraFailureBars"));
                    Assert.Same(reports.Failures, bars.ItemsSource);
                    var bar = Assert.Single(Descendants(bars).OfType<ProgressBar>());
                    Assert.Equal(2, bar.Maximum);
                    Assert.Equal(1, bar.Value);
                    var dateInputs = Descendants(view).OfType<System.Windows.Controls.Primitives.DatePickerTextBox>().Where(box => box.IsVisible).ToArray();
                    Assert.NotEmpty(dateInputs);
                    Assert.All(dateInputs, box => Assert.Equal(((SolidColorBrush)Application.Current.FindResource("TextBrush")).Color, ((SolidColorBrush)box.Foreground).Color));
                });
        }
        catch (Xunit.Sdk.XunitException failure) { visualDifferences.Add("Ergebnis-/Statistik-Testdaten: " + failure.Message); }
        finally
        {
            shell.Results.SelectedFile = null;
            foreach (var path in resultPaths) File.Delete(path);
            Directory.Delete(reportsFolder, true);
            shell.Results.Refresh();
        }

        VerifyAuraConfigurationPages(window, dispatcher, activate, deactivate, output, visualDifferences);
        shell.Page = ShellPage.Operator;
        activate();
        shell.Logout();
        Sta.Flush(dispatcher);
        Assert.False(shell.IsDeveloper);
        shell.Page = ShellPage.Access;
        Assert.NotEqual(ShellPage.Access, shell.Page);
        Assert.False(Descendants(window).OfType<RadioButton>().Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "Ablaufeditor").IsVisible);
        deactivate();
        shell.Login();
        Wait(() => shell.IsDeveloper, dispatcher);
        if (visualDifferences.Count > 0) throw new Xunit.Sdk.XunitException(string.Join(Environment.NewLine, visualDifferences));
    }

    private static void VerifyAuraFilteredRefresh(ResultsViewModel results, ListBox list, Dispatcher dispatcher, string path)
    {
        var previous = Assert.IsType<ResultFileInfo>(results.SelectedFile);
        var document = Assert.IsType<ResultDocumentViewModel>(results.Document);
        Assert.Equal(path, previous.Path);
        Assert.Equal(path, document.Path);
        // Execute the same command that the real Aktualisieren button binds to.
        results.RefreshCommand.Execute(null);
        Sta.Flush(dispatcher);
        var replacement = Assert.Single(list.Items.OfType<ResultFileInfo>(), file => file.Path == path);
        Assert.NotSame(previous, replacement);
        Assert.Same(replacement, results.SelectedFile);
        Assert.Same(replacement, list.SelectedItem);
        Assert.Same(document, results.Document);
    }

    private static string[] WriteAuraResultFixtures(string resultFolder, string reportsFolder)
    {
        var time = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var paths = new string[2];
        for (int index = 0; index < paths.Length; index++)
        {
            var rating = index == 0 ? ResultRating.Pass : ResultRating.Fail;
            var run = new ResultRun
            {
                RunId = $"aura-fixture-{index}", DutId = $"SN-00{index + 1}", Order = "A123",
                Station = "Prüfplatz 01", TestName = "AC-Prüfung", TestVersion = "1.0",
                Rating = rating, Started = time.AddMinutes(index), Ended = time.AddMinutes(index).AddSeconds(4),
                Events = [new(1, ResultEventKind.Step, "voltage", "Spannung", 1, time.AddMinutes(index),
                    rating, index == 0 ? 230d : 247.3d, "V", 220, 240)]
            };
            paths[index] = Path.Combine(resultFolder, ResultFileStore.FileNameFor(run));
            using (var stream = File.Create(paths[index])) ResultFile.Write(stream, run);
            File.Copy(paths[index], Path.Combine(reportsFolder, Path.GetFileName(paths[index])));
        }
        return paths;
    }

    private static void VerifyAuraConfigurationPages(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output, List<string> visualDifferences)
    {
        var shell = window.Shell;
        VerifyAuraPage<StationsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Stations, "27-pruefplatz",
            [shell.StationsPage.SaveCommand, shell.StationsPage.CheckCommand], view =>
                VerifyAuraReadableTable(view, "ResourcesGrid", Assert.IsType<DataGrid>(view.FindName("AuraResourcesGrid")), 90));
        VerifyAuraPage<SelectionView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Selection, "28-auswahl",
            [shell.SelectionPage.SaveCommand]);
        var settings = Assert.IsType<SettingsViewModel>(shell.SettingsPage);
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Settings, "29-datenbank",
            [settings.SaveCommand, settings.TestDatabaseCommand], view => VerifyAuraColumns(view, "DatabaseColumns", dispatcher));
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Notifications, "30-meldewege",
            [settings.SaveCommand, settings.TestMqttCommand, settings.TestHttpCommand, settings.TestOpcUaCommand],
            view =>
            {
                VerifyAuraColumns(view, "NotificationColumns", dispatcher);
                var security = Assert.IsType<CheckBox>(view.FindName("OpcUaSecurityCheck"));
                Assert.Contains(Descendants(security).OfType<TextBlock>(), text => text.TextWrapping == TextWrapping.Wrap);
            }, nativeRenderer: true);
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Access, "31-zugang",
            [shell.AccessPage.SaveCommand], view =>
            {
                VerifyAuraColumns(view, "AccessColumns", dispatcher);
                VerifyAuraReadableTable(view, "NormalUsersGrid", Assert.IsType<DataGrid>(view.FindName("AuraUsersGrid")), 120);
            });
        VerifyAuraPage<SystemView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Python, "32-python",
            [shell.SystemPage.Python.CreateCommand]);
        shell.SystemPage.ProbeDevices = false;
        var check = shell.SystemPage.RunCheckAsync();
        Wait(() => check.IsCompleted, dispatcher, "Aura: lokale Systemprüfung nicht beendet.");
        check.GetAwaiter().GetResult();
        Assert.NotEmpty(shell.SystemPage.Checks);
        VerifyAuraPage<SystemView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.System, "33-sicherung",
            [shell.SystemPage.RunCheckCommand, shell.SystemPage.BackupCommand], view =>
            {
                var grid = Assert.IsType<DataGrid>(view.FindName("AuraSystemChecksGrid"));
                VerifyAuraReadableTable(view, "SystemChecksGrid", grid, 90);
                Assert.True(double.IsNaN(grid.RowHeight));
            });
    }

    private static void VerifyAuraPage<T>(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output,
        List<string> visualDifferences, ShellPage page, string name, ICommand[] commands, Action<T>? additional = null, bool nativeRenderer = false) where T : UserControl
    {
        try { VerifyAuraPageCore(window, dispatcher, activate, deactivate, output, visualDifferences, page, name, commands, additional, nativeRenderer); }
        catch (Xunit.Sdk.XunitException failure) { visualDifferences.Add(page + ": " + failure.Message); }
    }

    private static void VerifyAuraPageCore<T>(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output,
        List<string> visualDifferences, ShellPage page, string name, ICommand[] commands, Action<T>? additional, bool nativeRenderer) where T : UserControl
    {
        window.Shell.Page = page;
        Sta.Flush(dispatcher);
        Assert.Equal(page, window.Shell.Page);
        var view = Assert.Single(Descendants(window).OfType<T>());
        Assert.True(view.IsVisible);
        var model = view.DataContext;
        var normalPanes = Descendants(view).OfType<AuraPaneButton>().Where(button => button.Pane is not null && button.Extent is not null)
            .Select(button => (Toggle: button, Extent: ReadPaneSize(button.Extent), Gap: ReadPaneSize(button.Gap), Visibility: button.Pane!.Visibility)).ToArray();
        var normalGrids = Descendants(view).OfType<DataGrid>().Where(grid => grid.IsVisible)
            .Select(grid => (Grid: grid, MinColumnWidth: grid.MinColumnWidth, RowHeight: grid.RowHeight, MinRowHeight: grid.MinRowHeight, Scroll: ScrollViewer.GetHorizontalScrollBarVisibility(grid))).ToArray();
        var normalTables = Descendants(view).OfType<DataGrid>().Where(grid => grid.IsVisible && IsSeparateNormalTable(grid))
            .Select(grid => (Grid: grid, Columns: grid.Columns.Select(column => (column.Width.Value, column.Width.UnitType)).ToArray(),
                Scroll: NativeHorizontalScroll(grid))).ToArray();
        var baseline = CaptureAuraPage(window, dispatcher, output, name + "-normal-vorher", nativeRenderer);
        foreach (var table in normalTables) Assert.True(table.Scroll == NativeHorizontalScroll(table.Grid),
            $"{table.Grid.Name}: normaler Scrollbalken nach Testaufnahme: {table.Scroll} -> {NativeHorizontalScroll(table.Grid)}");
        activate();
        try
        {
            Assert.Same(model, view.DataContext);
            Assert.Equal(page, window.Shell.Page);
            Assert.All(commands, command => Assert.Contains(Descendants(view).OfType<Button>(), button => ReferenceEquals(command, button.Command)));
            Assert.Contains(Descendants(window).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, window.Shell.TriggerEmergencyCommand));
            RenderAura(window, dispatcher, output, name + "-aura");
            CaptureMinimumPageBitmap(window, dispatcher, output, name + "-aura-1200x700");
            additional?.Invoke(view);
            VerifyAuraPaneButtons(view, dispatcher);
        }
        finally { deactivate(); }
        foreach (var normal in normalPanes)
        {
            Assert.Equal(normal.Extent, ReadPaneSize(normal.Toggle.Extent));
            Assert.Equal(normal.Gap, ReadPaneSize(normal.Toggle.Gap));
            Assert.Equal(normal.Visibility, normal.Toggle.Pane!.Visibility);
        }
        foreach (var normal in normalGrids)
        {
            Assert.Equal(normal.MinColumnWidth, normal.Grid.MinColumnWidth);
            Assert.Equal(normal.RowHeight, normal.Grid.RowHeight);
            Assert.Equal(normal.MinRowHeight, normal.Grid.MinRowHeight);
            Assert.Equal(normal.Scroll, ScrollViewer.GetHorizontalScrollBarVisibility(normal.Grid));
        }
        foreach (var table in normalTables)
        {
            Assert.True(table.Grid.IsVisible);
            Assert.Equal(table.Columns, table.Grid.Columns.Select(column => (column.Width.Value, column.Width.UnitType)).ToArray());
            Assert.True(table.Scroll == NativeHorizontalScroll(table.Grid),
                $"{table.Grid.Name}: normaler Scrollbalken nach Aura: {table.Scroll} -> {NativeHorizontalScroll(table.Grid)}");
        }
        var restored = CaptureAuraPage(window, dispatcher, output, name + "-normal-nachher", nativeRenderer);
        if (!baseline.SequenceEqual(restored)) visualDifferences.Add(page.ToString());
    }

    private static Visibility? NativeHorizontalScroll(DataGrid grid) =>
        Descendants(grid).OfType<ScrollViewer>().FirstOrDefault()?.ComputedHorizontalScrollBarVisibility;

    private static bool IsSeparateNormalTable(DataGrid grid) =>
        grid.Name is "ResultEventsGrid" or "ResourcesGrid" or "NormalUsersGrid" or "SystemChecksGrid";

    private static void VerifyAuraReadableTable(UserControl view, string normalName, DataGrid grid, double minimum)
    {
        var normal = Assert.IsType<DataGrid>(view.FindName(normalName));
        Assert.NotSame(normal, grid);
        Assert.False(normal.IsVisible);
        Assert.True(grid.IsVisible);
        Assert.Same(normal.ItemsSource, grid.ItemsSource);
        Assert.Equal(normal.Columns.Select(column => column.Header), grid.Columns.Select(column => column.Header));
        Assert.Equal(minimum, grid.MinColumnWidth);
        Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(grid));
        Assert.Equal(normal.IsReadOnly, grid.IsReadOnly);
        Assert.Equal(normal.CanUserAddRows, grid.CanUserAddRows);
        Assert.Equal(normal.CanUserDeleteRows, grid.CanUserDeleteRows);
    }

    private static GridLength? ReadPaneSize(DefinitionBase? definition) => definition switch
    {
        ColumnDefinition column => column.Width,
        RowDefinition row => row.Height,
        _ => null
    };

    private static void VerifyAuraPaneButtons(FrameworkElement view, Dispatcher dispatcher)
    {
        foreach (var toggle in Descendants(view).OfType<AuraPaneButton>().Where(button => button.IsVisible).ToArray())
        {
            var pane = Assert.IsAssignableFrom<FrameworkElement>(toggle.Pane);
            Assert.NotNull(toggle.Extent);
            Assert.True(pane.IsVisible);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Sta.Flush(dispatcher);
            Assert.False(pane.IsVisible);
            Assert.Contains("zeigen", toggle.Content?.ToString());
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Sta.Flush(dispatcher);
            Assert.True(pane.IsVisible);
            Assert.Contains("ausblenden", toggle.Content?.ToString());
        }
    }

    private static void VerifyAuraColumns(UserControl view, string name, Dispatcher dispatcher)
    {
        var panel = Assert.IsType<AuraColumnsPanel>(view.FindName(name));
        Assert.True(panel.IsVisible);
        Assert.True(panel.ActualWidth > 200);
        Assert.All(panel.Children.OfType<FrameworkElement>().Where(child => child.IsVisible), child => Assert.True(child.ActualWidth > 100));
        var toggle = Assert.Single(panel.Children.OfType<CheckBox>());
        Assert.False(panel.SingleColumn);
        toggle.IsChecked = true;
        Sta.Flush(dispatcher);
        Assert.True(panel.SingleColumn);
        toggle.IsChecked = false;
        Sta.Flush(dispatcher);
        Assert.False(panel.SingleColumn);
    }

    private static void VerifyAuraSources(MainWindow owner, Dispatcher dispatcher, Action activate, Action deactivate, string output, ProgramSourcesViewModel sources, List<string> visualDifferences)
    {
        var view = new ProgramSourcesView { DataContext = sources };
        var host = new Window { Owner = owner, Content = view, Width = 1200, Height = 700, ShowInTaskbar = false, ShowActivated = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
        try
        {
            host.Show();
            Sta.Flush(dispatcher);
            var baseline = CaptureAuraPage(host, dispatcher, output, "24-programmquellen-normal-vorher");
            activate();
            try
            {
                Assert.Same(sources, view.DataContext);
                VerifyAuraColumns(view, "SourcesColumns", dispatcher);
                Assert.Contains(Descendants(view).OfType<Button>(), button => ReferenceEquals(button.Command, sources.SaveSourceCommand));
                Assert.Contains(Descendants(view).OfType<Button>(), button => ReferenceEquals(button.Command, sources.SaveAssignmentCommand));
                Assert.Contains(Descendants(view).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, owner.Shell.TriggerEmergencyCommand));
                CapturePageBitmap(host, dispatcher, output, "24-programmquellen-aura");
                CaptureMinimumPageBitmap(host, dispatcher, output, "24-programmquellen-aura-1200x700");
            }
            finally { deactivate(); }
            var restored = CaptureAuraPage(host, dispatcher, output, "24-programmquellen-normal-nachher");
            if (!baseline.SequenceEqual(restored)) visualDifferences.Add("Programmquellen");
        }
        finally { host.Close(); Sta.Flush(dispatcher); }
        VerifyAuraSourceDialog(owner, dispatcher, activate, deactivate, output, sources);
    }

    private static void VerifyAuraSourceDialog(MainWindow owner, Dispatcher dispatcher, Action activate, Action deactivate, string output, ProgramSourcesViewModel sources)
    {
        activate();
        try
        {
            Exception? failure = null;
            dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                var dialog = owner.OwnedWindows.OfType<Window>().Single(window => window.Title == "Programmquellen & Versionen");
                try
                {
                    // WPF can reduce a requested window size on a smaller desktop
                    // (the CI runner clamps 1180 to 1044). Tests must exercise
                    // the visible dialog at that actual size, not assume a monitor.
                    Assert.InRange(dialog.ActualWidth, dialog.MinWidth, 1180d);
                    Assert.InRange(dialog.ActualHeight, dialog.MinHeight, 700d);
                    if (SystemParameters.WorkArea.Width >= 1180) Assert.Equal(1180, dialog.ActualWidth);
                    if (SystemParameters.WorkArea.Height >= 700) Assert.Equal(700, dialog.ActualHeight);
                    var panel = Assert.IsType<ProgramSourcesView>(dialog.Content);
                    Assert.Same(sources, panel.DataContext);
                    Assert.Contains(Descendants(panel).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, owner.Shell.TriggerEmergencyCommand));
                    VerifyAuraColumns(panel, "SourcesColumns", dispatcher);
                    var confirmation = Assert.Single(Descendants(panel).OfType<CheckBox>(), box => Equals(box.Content, "Alle verbundenen Plätze sind in Wartung; kompatible Software ist ausgerollt."));
                    Assert.Contains(Descendants(confirmation).OfType<TextBlock>(), text => text.TextWrapping == TextWrapping.Wrap);
                    CapturePageBitmap(dialog, dispatcher, output, "24-programmquellen-dialog-aura");
                }
                catch (Exception error) { failure = error; }
                finally { dialog.Close(); }
            }));
            var open = Assert.Single(Descendants(owner).OfType<Button>(), button => Equals(button.Content, "Programmquellen & Versionen …"));
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(failure);
        }
        finally { deactivate(); }
    }

    private static byte[] CaptureAuraPage(Window window, Dispatcher dispatcher, string output, string name, bool nativeRenderer = false)
    {
        CapturePageBitmap(window, dispatcher, output, name + "-original");
        // Form captions on the Notifications page already produce exact
        // native rasters. Compare the full native 1200×700 image, rather than
        // forcing the extra aliased renderer (which itself introduced 19
        // one-level colour changes in glyphs on CI #1066).
        var native = nativeRenderer ? CaptureMinimumPageBitmap(window, dispatcher, output, name) : null;
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        // Save the native raster separately. The additional exact capture
        // normalizes WPF's renderer (including per-template edge and glyph
        // rendering) and requests a complete fresh layout. The Release audit
        // header and the Git ComboBox otherwise retain fractional edge/glyph
        // cache differences from the previous theme. No pixels are masked.
        var visuals = Descendants(content).OfType<FrameworkElement>().Prepend(content)
            .Where(element => element.IsVisible).Distinct().ToArray();
        var localValues = new List<(DependencyObject Element, DependencyProperty Property)>();
        void SetCaptureValue(DependencyObject element, DependencyProperty property, object value)
        {
            if (element.ReadLocalValue(property) != DependencyProperty.UnsetValue) return;
            element.SetValue(property, value);
            localValues.Add((element, property));
        }
        try
        {
            foreach (var visual in visuals)
            {
                SetCaptureValue(visual, FrameworkElement.UseLayoutRoundingProperty, true);
                SetCaptureValue(visual, UIElement.SnapsToDevicePixelsProperty, true);
                SetCaptureValue(visual, RenderOptions.EdgeModeProperty, EdgeMode.Aliased);
                SetCaptureValue(visual, TextOptions.TextFormattingModeProperty, TextFormattingMode.Display);
                SetCaptureValue(visual, TextOptions.TextRenderingModeProperty, TextRenderingMode.Aliased);
                SetCaptureValue(visual, TextOptions.TextHintingModeProperty, TextHintingMode.Fixed);
                visual.InvalidateMeasure();
                visual.InvalidateArrange();
                visual.InvalidateVisual();
            }
            Sta.Flush(dispatcher);
            var normalized = CaptureMinimumPageBitmap(window, dispatcher, output, nativeRenderer ? name + "-normalized" : name);
            return native ?? normalized;
        }
        finally
        {
            foreach (var (element, property) in Enumerable.Reverse(localValues)) element.ClearValue(property);
            Sta.Flush(dispatcher);
        }
    }

    private static byte[] CaptureMinimumPageBitmap(Window window, Dispatcher dispatcher, string output, string name)
    {
        // Lay out the same live controls at the exact acceptance resolution,
        // independently of the size imposed by the runner's desktop. Preserve
        // the native-sized screenshot too, and restore the host's layout.
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        const int width = 1200, height = 700;
        try
        {
            // The dispatcher may fire the real clock during the preceding
            // layout/renderer setup on a slow runner. Freeze the fixture's
            // timestamp just before the synchronous measure and render.
            if (window is MainWindow main)
                Assert.IsType<TextBlock>(main.FindName("ClockText")).Text = "Mo, 28.12.2026   12:00";
            var size = new Size(width, height);
            content.Measure(size);
            content.Arrange(new Rect(size));
            Assert.Equal((double)width, content.ActualWidth);
            Assert.Equal((double)height, content.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(output, name + ".png"))) encoder.Save(stream);
            var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
        finally
        {
            // Restore the native viewport without changing any column widths or
            // replaying WPF's internal star-column calculations.
            content.InvalidateMeasure();
            content.InvalidateArrange();
            window.InvalidateMeasure();
            window.UpdateLayout();
            Sta.Flush(dispatcher);
        }
    }

    private static byte[] CapturePageBitmap(Window window, Dispatcher dispatcher, string output, string name)
    {
        Keyboard.ClearFocus();
        Sta.Flush(dispatcher);
        foreach (var scroll in Descendants(window).OfType<ScrollViewer>().Where(scroll => scroll.IsVisible))
        {
            scroll.ScrollToTop();
            scroll.ScrollToLeftEnd();
        }
        Sta.Flush(dispatcher);
        if (window is MainWindow main) return RenderAura(main, dispatcher, output, name);
        window.UpdateLayout();
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        var width = (int)Math.Ceiling(content.ActualWidth);
        var height = (int)Math.Ceiling(content.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(output, name + ".png"))) encoder.Save(stream);
        var bytes = new byte[width * height * 4]; bitmap.CopyPixels(bytes, width * 4, 0);
        return bytes;
    }
}
