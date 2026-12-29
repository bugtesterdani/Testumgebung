using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Converters;
using Testumgebung.Desktop.Themes;
using Testumgebung.Desktop.Views;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyAuraOperatorDashboard(MainWindow window, Dispatcher dispatcher, StationViewModel station, OperatorContentViewModel prompt)
    {
        var view = Assert.Single(Descendants(window).OfType<OperatorView>());
        var hero = Assert.IsType<AuraMeasurementHero>(view.FindName("MeasurementHero"));
        Assert.True(hero.IsVisible);
        Assert.Same(station.LatestVisibleMeasurement, hero.Measurement);
        Assert.Equal(2, station.Measurements.Count);
        var reading = Assert.IsType<MeasurementRow>(hero.DisplayedMeasurement);
        Assert.Equal("Spannung", reading.Name);
        Assert.Equal(230d, reading.NumericValue);
        Assert.Equal(220d, reading.LowLimit);
        Assert.Equal(240d, reading.HighLimit);
        Assert.Equal(ResultRating.Pass, reading.Rating);
        var band = AuraLimitBand.Geometry(reading)!.Value;
        Assert.Equal(0.5, band.Marker, 10);
        var overview = Assert.IsType<Border>(view.FindName("OverviewCard"));
        Assert.Equal(3, Grid.GetRow(overview));
        Assert.Equal(5, Grid.GetColumnSpan(overview));
        var button = Assert.Single(Descendants(view).OfType<Button>(), b => ReferenceEquals(b.Command, prompt.ConfirmCommand));
        Assert.True(button.IsVisible && button.IsEnabled);
        var details = Assert.IsType<Border>(view.FindName("MeasurementDetails"));
        var detailsToggle = Assert.IsType<CheckBox>(view.FindName("AuraDetailsToggle"));
        detailsToggle.IsChecked = false;
        Sta.Flush(dispatcher);
        Assert.Equal(Visibility.Collapsed, details.Visibility);
        Assert.Same(reading, hero.DisplayedMeasurement);
        detailsToggle.IsChecked = true;
        var protocol = Assert.IsType<Border>(view.FindName("ProtocolCard"));
        var protocolToggle = Assert.IsType<CheckBox>(view.FindName("AuraProtocolToggle"));
        protocolToggle.IsChecked = true;
        window.UpdateLayout(); Sta.Flush(dispatcher);
        Assert.Equal(Visibility.Visible, protocol.Visibility);
        Assert.True(protocol.ActualHeight > 0);
        protocolToggle.IsChecked = false;
        var stepsToggle = Assert.IsType<CheckBox>(view.FindName("AuraStepsToggle"));
        stepsToggle.IsChecked = false; Sta.Flush(dispatcher);
        Assert.Equal(Visibility.Collapsed, overview.Visibility);
        stepsToggle.IsChecked = true; Sta.Flush(dispatcher);
        Assert.Equal(Visibility.Visible, overview.Visibility);
        Assert.Same(prompt, station.ActiveContent);
        Assert.Same(button, Assert.Single(Descendants(view).OfType<Button>(), b => ReferenceEquals(b.Command, prompt.ConfirmCommand)));
    }

    private static void VerifyAuraScanLayout(Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var project = new TestProject(new Testumgebung.Domain.Definitions.TestDefinition("Scan", "1", new("i", "Init"), new("l", "Loop"), new("e", "End")));
        var setup = StationSetup.Default(project, 1);
        setup.Stations[0].Selection = new SelectionConfig { OrderSession = false };
        var shell = new ShellViewModel(project: project, stations: new StationCoordinator(setup, new ResourceManager()));
        var station = shell.SelectedStation;
        station.Selection.Activate();
        var view = new OperatorView { DataContext = shell };
        view.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        var host = Sta.ShowHost(view);
        host.Width = 1100; host.Height = 650;
        try
        {
            Sta.Flush(dispatcher);
            var card = Assert.IsType<Border>(view.FindName("ScanCard"));
            var scanLabel = Assert.IsType<TextBlock>(view.FindName("ScanLabel"));
            Assert.Equal(TextWrapping.NoWrap, scanLabel.TextWrapping);
            var box = Assert.IsType<TextBox>(view.FindName("KennungBox"));
            Assert.True(card.IsVisible);
            Assert.Equal(Dock.Top, DockPanel.GetDock(card));
            var enter = Assert.Single(box.InputBindings.OfType<KeyBinding>());
            Assert.Same(station.Selection.AssignCommand, enter.Command);
            box.Text = "000123";
            box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
            Assert.Equal("000123", station.Selection.ScanText);
            var overlay = Assert.Single(Descendants(view).OfType<HtmlOperatorOverlay>());
            activate();
            Assert.Equal(Dock.Bottom, DockPanel.GetDock(card));
            Assert.True(card.IsVisible);
            Assert.Equal(TextWrapping.Wrap, scanLabel.TextWrapping);
            Assert.IsType<RadialGradientBrush>(view.Background);
            Assert.Same(box, view.FindName("KennungBox"));
            Assert.Equal("000123", box.Text);
            Assert.Same(station.Selection.AssignCommand, enter.Command);
            Assert.Same(overlay, Assert.Single(Descendants(view).OfType<HtmlOperatorOverlay>()));
            view.UpdateLayout(); Sta.Flush(dispatcher);
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine(output, "07-aura-scan.png"))) encoder.Save(stream);
            deactivate();
            Assert.Equal(Dock.Top, DockPanel.GetDock(card));
            Assert.Equal(TextWrapping.NoWrap, scanLabel.TextWrapping);
            Assert.Equal("000123", box.Text);
        }
        finally
        {
            if (AuraState.Current.IsActive) deactivate();
            station.Selection.End("Test beendet");
            host.Close(); Sta.Flush(dispatcher);
        }
    }

    private static void EmitAuraMeasurement(StationViewModel station, string name, double value, ResultRating rating)
        => typeof(StationViewModel).GetMethod("Handle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(station, [new Testumgebung.Engine.StepCompleted(rating, value, "V", 220, 240, null, false)
                { Time = DateTimeOffset.UnixEpoch, RunId = "paired-preview", NodeId = name, Path = name }]);

    private static void VerifyAuraPairedDashboard(PairedStationsView view, StationViewModel first, StationViewModel second, Dispatcher dispatcher, string output)
    {
        Assert.False(AuraState.Current.IsActive);
        // An unattached visual does not receive application resource invalidation.
        // Host the same live paired view before toggling Aura, as the real shell does.
        view.Width = 1200; view.Height = 700;
        view.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        // CI's physical desktop is narrower than 1200 pixels. Keep the actual logical
        // 1200×700 layout in a fitted host, avoiding a clipped right-hand pane.
        var host = Sta.ShowHost(new Viewbox { Child = view, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        try
        {
            host.Width = 1200; host.Height = 700;
            Sta.Flush(dispatcher);
            var overlays = Descendants(view).OfType<HtmlOperatorOverlay>().ToArray();
            Assert.Equal(2, overlays.Length);
            var firstPrompt = Assert.IsType<OperatorContentViewModel>(first.ActiveContent);
            var secondPrompt = Assert.IsType<OperatorContentViewModel>(second.ActiveContent);
            var resources = Application.Current.Resources.MergedDictionaries;
            var aura = new ResourceDictionary { Source = new Uri("/Testumgebung.Desktop;component/Themes/Aura.xaml", UriKind.Relative) };
            resources.Add(aura);
            AuraState.Current.SetActive(true);
            try
            {
                var size = new Size(1200, 700);
                host.UpdateLayout(); Sta.Flush(dispatcher);
                Assert.Equal(size.Width, view.ActualWidth);
                Assert.Equal(size.Height, view.ActualHeight);
                var heroes = Descendants(view).OfType<AuraMeasurementHero>().ToArray();
                Assert.Equal(2, heroes.Length);
                var left = Assert.Single(heroes, h => ReferenceEquals(h.Measurement, first.LatestVisibleMeasurement));
                var right = Assert.Single(heroes, h => ReferenceEquals(h.Measurement, second.LatestVisibleMeasurement));
                Assert.Equal("230", left.DisplayedMeasurement!.Value);
                Assert.Equal("229", right.DisplayedMeasurement!.Value);
                // Both actual station trace previews derive their own display slopes and cursor.
                var leftGradient = Assert.IsType<WaveformPlotViewModel>(first.LiveWaveform.AuraGradientPlot);
                var rightGradient = Assert.IsType<WaveformPlotViewModel>(second.LiveWaveform.AuraGradientPlot);
                Assert.NotSame(leftGradient, rightGradient);
                first.LiveWaveform.CursorTime = .5;
                Assert.Equal("1 V/s", Assert.Single(leftGradient.Channels).CursorText);
                Assert.Null(rightGradient.CursorTime);
                second.LiveWaveform.CursorTime = .5;
                Assert.Equal("-1 V/s", Assert.Single(rightGradient.Channels).CursorText);
                first.LiveWaveform.CursorTime = null;
                second.LiveWaveform.CursorTime = null;
                Assert.True(left.IsVisible && right.IsVisible);
                Assert.True(left.ActualHeight > 0 && right.ActualHeight > 0);
                Assert.IsType<RadialGradientBrush>(view.Background);
                var cardBrush = Assert.IsType<SolidColorBrush>(Application.Current.FindResource("CardSurfaceBrush"));
                Assert.All(Descendants(view).OfType<PairedStationPane>(), pane =>
                    Assert.Equal(cardBrush.Color,
                        Assert.IsType<SolidColorBrush>(Assert.IsType<Border>(pane.Content).Background).Color));
                Assert.Same(firstPrompt, first.ActiveContent);
                Assert.Same(secondPrompt, second.ActiveContent);
                Assert.Equal(overlays, Descendants(view).OfType<HtmlOperatorOverlay>().ToArray());
                Assert.Equal(2, Descendants(view).OfType<TextBox>().Count(t => t.IsEnabled
                    && t.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "Input"));
                var errorLabel = Assert.Single(Descendants(view).OfType<TextBlock>(), t =>
                    ReferenceEquals(t.DataContext, firstPrompt)
                    && t.GetBindingExpression(TextBlock.TextProperty)?.ParentBinding.Path.Path == "Error");
                Assert.Equal(Visibility.Collapsed, errorLabel.Visibility);
                firstPrompt.Input = "";
                firstPrompt.Confirm();
                Sta.Flush(dispatcher);
                Assert.True(firstPrompt.IsAwaiting);
                Assert.False(string.IsNullOrEmpty(firstPrompt.Error));
                Assert.Equal(Visibility.Visible, errorLabel.Visibility);
                Assert.Equal(firstPrompt.Error, errorLabel.Text);
                firstPrompt.Input = "SN-001";
                Sta.Flush(dispatcher);
                Assert.Equal(Visibility.Collapsed, errorLabel.Visibility);
                EmitAuraMeasurement(first, "Spannung", 247d, ResultRating.Fail);
                Assert.Same(first.LatestVisibleMeasurement, left.DisplayedMeasurement);
                Assert.Equal(247d, left.DisplayedMeasurement!.NumericValue);
                Assert.Equal("229", right.DisplayedMeasurement!.Value);
                first.ShowAllMeasurements = false;
                EmitAuraMeasurement(first, "Spannung", 230d, ResultRating.Pass);
                Assert.Null(left.DisplayedMeasurement);
                Assert.Equal("229", right.DisplayedMeasurement!.Value);
                first.ShowAllMeasurements = true;
                Assert.Equal("230", left.DisplayedMeasurement!.Value);
                view.UpdateLayout(); Sta.Flush(dispatcher);
                var bitmap = new RenderTargetBitmap(1200, 700, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                var directory = Path.Combine(Directory.GetParent(output)!.FullName, "coverage", "ci", "aura");
                Directory.CreateDirectory(directory);
                using var stream = File.Create(Path.Combine(directory, "06-aura-zwei-pruefplaetze.png"));
                encoder.Save(stream);
            }
            finally
            {
                resources.Remove(aura);
                AuraState.Current.SetActive(false);
                Sta.Flush(dispatcher);
            }
            Assert.Same(firstPrompt, first.ActiveContent);
            Assert.Same(secondPrompt, second.ActiveContent);
            Assert.Equal(overlays, Descendants(view).OfType<HtmlOperatorOverlay>().ToArray());
        }
        finally { host.Close(); Sta.Flush(dispatcher); }
    }
}

public sealed class AuraLimitBandTests
{
    [Theory]
    [InlineData(230d, 220d, 240d, 0.25, 0.75, 0.5)]
    [InlineData(200d, 220d, 240d, 0.25, 0.75, 0d)]
    [InlineData(260d, 220d, 240d, 0.25, 0.75, 1d)]
    [InlineData(5d, 5d, 5d, 0.5, 0.5, 0.5)]
    [InlineData(4d, 5d, 5d, 0.5, 0.5, 0.1)]
    [InlineData(6d, 5d, 5d, 0.5, 0.5, 0.9)]
    [InlineData(10d, 10d, null, 0.5, 1d, 0.5)]
    [InlineData(10d, null, 10d, 0d, 0.5, 0.5)]
    [InlineData(0d, -double.MaxValue, double.MaxValue, 0.25, 0.75, 0.5)]
    public void Band_uses_only_actual_bounds(double value, double? low, double? high, double left, double right, double marker)
    {
        var band = AuraLimitBand.Geometry(new("Wert", "Wert", "V", "Grenze", ResultRating.Fail)
            { NumericValue = value, LowLimit = low, HighLimit = high })!.Value;
        Assert.Equal(left, band.Left, 10);
        Assert.Equal(right, band.Right, 10);
        Assert.Equal(marker, band.Marker, 10);
    }

    [Theory]
    [InlineData(null, 0d, 1d)]
    [InlineData(double.NaN, 0d, 1d)]
    [InlineData(0d, null, null)]
    [InlineData(0d, 2d, 1d)]
    [InlineData(0d, double.NegativeInfinity, 1d)]
    [InlineData(0d, null, double.PositiveInfinity)]
    public void Unusable_band_is_not_invented(double? value, double? low, double? high)
    {
        Assert.Null(AuraLimitBand.Geometry(new("Wert", "—", "V", "—", ResultRating.Error)
            { NumericValue = value, LowLimit = low, HighLimit = high }));
        Assert.Null(AuraLimitBand.Geometry(null));
    }

    [Theory]
    [InlineData(ResultRating.Pass, "Pass", "✓ PASS")]
    [InlineData(ResultRating.Fail, "Fail", "✕ FAIL")]
    [InlineData(ResultRating.Error, "Error", "! ERROR")]
    [InlineData(ResultRating.NResult, "NResult", "NRESULT")]
    public void Paired_rating_words_and_symbols_do_not_change_normal(ResultRating rating, string normal, string aura)
    {
        var converter = new AuraRatingTextConverter();
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(normal, converter.Convert([rating, false], typeof(string), "", culture));
        Assert.Equal(aura, converter.Convert([rating, true], typeof(string), "", culture));
    }
}
