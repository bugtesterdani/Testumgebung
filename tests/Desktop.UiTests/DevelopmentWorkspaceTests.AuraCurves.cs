using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Themes;
using Testumgebung.Desktop.Views;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyAuraCurves(Dispatcher dispatcher, Action activate, Action deactivate, string output)
    {
        var vm = new WaveformPlotViewModel();
        var primary = new WaveformPlot { DataContext = vm, Height = 290 };
        var gradientPanel = new AuraGradientPanel { DataContext = vm };
        gradientPanel.SetResourceReference(UIElement.VisibilityProperty, "AuraOnlyVisibility");
        var content = new StackPanel { Width = 1200, Height = 700, Margin = new Thickness(0) };
        content.SetResourceReference(Panel.BackgroundProperty, "BackgroundBrush");
        content.Children.Add(primary);
        content.Children.Add(gradientPanel);
        var host = Sta.ShowHost(new Viewbox { Child = content, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
        host.Width = 1200; host.Height = 700;
        try
        {
            var times = Enumerable.Range(0, 301).Select(i => i * .001).ToArray();
            var wave = new Waveform("Spannung", "V", 0, DateTimeOffset.UnixEpoch,
                times.Select(t => 2 + 2 * Math.Sin(t * 40) + t * 5).ToArray(), times);
            vm.SetData(new WaveformSet([wave]));
            vm.CursorTime = .12;
            Sta.Flush(dispatcher);
            Assert.False(gradientPanel.IsVisible);
            Assert.Null(vm.AuraGradientPlot);
            var baseline = CaptureAuraCurve(content, output, "08-kurven-normal-vorher");
            activate();
            host.UpdateLayout(); Sta.Flush(dispatcher);
            Assert.True(gradientPanel.IsVisible);
            var derived = Assert.IsType<WaveformPlotViewModel>(vm.AuraGradientPlot);
            var gradientPlot = Assert.Single(Descendants(gradientPanel).OfType<WaveformPlot>());
            Assert.Same(derived, gradientPlot.DataContext);
            Assert.True(gradientPlot.IsVisible);
            Assert.NotEmpty(derived.Series);
            Assert.Equal(vm.CursorX, derived.CursorX);
            var primarySurface = Assert.IsType<Grid>(primary.FindName("PlotSurface"));
            var gradientSurface = Assert.IsType<Grid>(gradientPlot.FindName("PlotSurface"));
            Assert.Equal(primarySurface.TranslatePoint(new Point(), content).X,
                gradientSurface.TranslatePoint(new Point(), content).X, 5);
            Assert.Equal(primarySurface.TranslatePoint(new Point(1000, 0), content).X,
                gradientSurface.TranslatePoint(new Point(1000, 0), content).X, 5);
            CaptureAuraCurve(content, output, "09-aura-kurven-getrennt");
            gradientPlot.BeginGesture(new Point(600, 100), 1);
            gradientPlot.EndGesture(600);
            Assert.Equal(vm.CursorTime, derived.CursorTime);
            var toggle = Assert.IsType<CheckBox>(gradientPanel.FindName("OverlayToggle"));
            Assert.True(toggle.IsEnabled);
            toggle.IsChecked = true;
            Sta.Flush(dispatcher);
            Assert.True(vm.AuraGradientOverlay);
            Assert.False(gradientPlot.IsVisible);
            Assert.NotEmpty(derived.Series);
            CaptureAuraCurve(content, output, "10-aura-kurven-ueberlagert");
            vm.CursorTime = .12;
            deactivate();
            host.UpdateLayout(); Sta.Flush(dispatcher);
            Assert.Null(vm.AuraGradientPlot);
            Assert.False(gradientPanel.IsVisible);
            var restored = CaptureAuraCurve(content, output, "11-kurven-normal-nachher");
            Assert.True(baseline.SequenceEqual(restored), "Normaler Kurvenplot muss nach Aura pixelgleich sein.");
        }
        finally
        {
            if (AuraState.Current.IsActive) deactivate();
            host.Close();
        }
    }

    private static byte[] CaptureAuraCurve(FrameworkElement content, string output, string name)
    {
        content.UpdateLayout();
        var width = (int)content.ActualWidth;
        var height = (int)content.ActualHeight;
        Assert.Equal(1200, width);
        Assert.Equal(700, height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(output, name + ".png"))) encoder.Save(stream);
        var bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        return bytes;
    }
}
