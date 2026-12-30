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
        VerifyAuraSources(window, dispatcher, activate, deactivate, output, releases.Sources, visualDifferences);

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
                    Assert.Contains(Descendants(view).OfType<DataGrid>(), table => ReferenceEquals(table.ItemsSource, document.Events));
                    var list = Assert.IsType<ListBox>(view.FindName("ResultFilesList"));
                    var search = Assert.IsType<TextBox>(view.FindName("AuraResultSearch"));
                    search.Text = "kein-treffer-fixture";
                    Sta.Flush(dispatcher);
                    Assert.Same(shell.Results.SelectedFile, Assert.Single(list.Items.OfType<ResultFileInfo>()));
                    search.Text = "SN-002";
                    Sta.Flush(dispatcher);
                    Assert.Contains(list.Items.OfType<ResultFileInfo>(), file => file.FileName.Contains("SN-002", StringComparison.Ordinal));
                    Assert.Same(document, shell.Results.Document);
                    search.Clear();
                    Sta.Flush(dispatcher);
                });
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
                });
        }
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
        Assert.Empty(visualDifferences);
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
            [shell.StationsPage.SaveCommand, shell.StationsPage.CheckCommand]);
        VerifyAuraPage<SelectionView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Selection, "28-auswahl",
            [shell.SelectionPage.SaveCommand]);
        var settings = Assert.IsType<SettingsViewModel>(shell.SettingsPage);
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Settings, "29-datenbank",
            [settings.SaveCommand, settings.TestDatabaseCommand], view => VerifyAuraColumns(view, "DatabaseColumns", dispatcher));
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Notifications, "30-meldewege",
            [settings.SaveCommand, settings.TestMqttCommand, settings.TestHttpCommand, settings.TestOpcUaCommand],
            view => VerifyAuraColumns(view, "NotificationColumns", dispatcher));
        VerifyAuraPage<SettingsView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Access, "31-zugang",
            [shell.AccessPage.SaveCommand], view => VerifyAuraColumns(view, "AccessColumns", dispatcher));
        VerifyAuraPage<SystemView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.Python, "32-python",
            [shell.SystemPage.Python.CreateCommand]);
        shell.SystemPage.ProbeDevices = false;
        var check = shell.SystemPage.RunCheckAsync();
        Wait(() => check.IsCompleted, dispatcher, "Aura: lokale Systemprüfung nicht beendet.");
        check.GetAwaiter().GetResult();
        Assert.NotEmpty(shell.SystemPage.Checks);
        VerifyAuraPage<SystemView>(window, dispatcher, activate, deactivate, output, visualDifferences, ShellPage.System, "33-sicherung",
            [shell.SystemPage.RunCheckCommand, shell.SystemPage.BackupCommand]);
    }

    private static void VerifyAuraPage<T>(MainWindow window, Dispatcher dispatcher, Action activate, Action deactivate, string output,
        List<string> visualDifferences, ShellPage page, string name, ICommand[] commands, Action<T>? additional = null) where T : UserControl
    {
        window.Shell.Page = page;
        Sta.Flush(dispatcher);
        Assert.Equal(page, window.Shell.Page);
        var view = Assert.Single(Descendants(window).OfType<T>());
        Assert.True(view.IsVisible);
        var model = view.DataContext;
        var normalPanes = Descendants(view).OfType<AuraPaneButton>().Where(button => button.Pane is not null && button.Extent is not null)
            .Select(button => (Toggle: button, Extent: ReadPaneSize(button.Extent), Gap: ReadPaneSize(button.Gap), Visibility: button.Pane!.Visibility)).ToArray();
        var baseline = CaptureAuraPage(window, dispatcher, output, name + "-normal-vorher");
        activate();
        try
        {
            Assert.Same(model, view.DataContext);
            Assert.Equal(page, window.Shell.Page);
            Assert.All(commands, command => Assert.Contains(Descendants(view).OfType<Button>(), button => ReferenceEquals(command, button.Command)));
            Assert.Contains(Descendants(window).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, window.Shell.TriggerEmergencyCommand));
            additional?.Invoke(view);
            RenderAura(window, dispatcher, output, name + "-aura");
            VerifyAuraPaneButtons(view, dispatcher);
        }
        finally { deactivate(); }
        foreach (var normal in normalPanes)
        {
            Assert.Equal(normal.Extent, ReadPaneSize(normal.Toggle.Extent));
            Assert.Equal(normal.Gap, ReadPaneSize(normal.Toggle.Gap));
            Assert.Equal(normal.Visibility, normal.Toggle.Pane!.Visibility);
        }
        var restored = CaptureAuraPage(window, dispatcher, output, name + "-normal-nachher");
        if (!baseline.SequenceEqual(restored)) visualDifferences.Add(page.ToString());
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
                    Assert.Equal(1180, dialog.Width);
                    Assert.Equal(700, dialog.Height);
                    var panel = Assert.IsType<ProgramSourcesView>(dialog.Content);
                    Assert.Same(sources, panel.DataContext);
                    Assert.Contains(Descendants(panel).OfType<Button>(), button => button.IsVisible && ReferenceEquals(button.Command, owner.Shell.TriggerEmergencyCommand));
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

    private static byte[] CaptureAuraPage(Window window, Dispatcher dispatcher, string output, string name)
    {
        CapturePageBitmap(window, dispatcher, output, name + "-original");
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        // Keep the unmodified product raster above. In the exact additional raster,
        // snap the WPF layout and borders to whole pixels as well as glyphs:
        // DataGrid star-column remeasurement can otherwise change fractional header
        // edge coverage after a resize (20 edge pixels in the Release audit table).
        // No masks, thresholds, or skipped pixels are used in either comparison.
        Assert.Same(DependencyProperty.UnsetValue, content.ReadLocalValue(FrameworkElement.UseLayoutRoundingProperty));
        Assert.Same(DependencyProperty.UnsetValue, content.ReadLocalValue(UIElement.SnapsToDevicePixelsProperty));
        content.UseLayoutRounding = true;
        content.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(content, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(content, TextRenderingMode.Aliased);
        TextOptions.SetTextHintingMode(content, TextHintingMode.Fixed);
        try { return CapturePageBitmap(window, dispatcher, output, name); }
        finally
        {
            content.ClearValue(TextOptions.TextFormattingModeProperty);
            content.ClearValue(TextOptions.TextRenderingModeProperty);
            content.ClearValue(TextOptions.TextHintingModeProperty);
            content.ClearValue(FrameworkElement.UseLayoutRoundingProperty);
            content.ClearValue(UIElement.SnapsToDevicePixelsProperty);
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
