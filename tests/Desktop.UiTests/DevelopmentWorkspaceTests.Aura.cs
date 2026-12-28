using System.Diagnostics;
using Testumgebung.Desktop.Controls;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Themes;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    [Fact]
    public void Aura_requires_five_clicks_in_three_seconds_and_reset_clears_the_sequence()
    {
        var sequence = new AuraClickSequence();
        var second = Stopwatch.Frequency;
        for (var i = 0; i < 4; i++) Assert.False(sequence.Click(i * second / 2));
        Assert.True(sequence.Click(3 * second));
        for (var i = 0; i < 5; i++) Assert.False(sequence.Click((10 + i) * second));
        sequence.Reset();
        for (var i = 0; i < 4; i++) Assert.False(sequence.Click((20 + i) * second / 10));
        sequence.Reset();
        Assert.False(sequence.Click(30 * second));
    }

    private static void VerifyAuraMilestone(MainWindow window, Dispatcher dispatcher, string projectDirectory)
    {
        var shell = window.Shell;
        var station = shell.SelectedStation;
        var logo = Assert.IsType<Image>(window.FindName("AppLogo"));
        var off = Assert.IsType<Button>(window.FindName("AuraOffButton"));
        var emergency = Descendants(window).OfType<Button>().Single(b => ReferenceEquals(b.Command, shell.TriggerEmergencyCommand));
        var emergencyCommand = emergency.Command;
        Assert.False(AuraState.Current.IsActive);
        Assert.Equal(Visibility.Collapsed, off.Visibility);
        window.Width = 1200; window.Height = 700;
        shell.Login();
        shell.Page = ShellPage.Operator;
        Sta.Flush(dispatcher);
        var originalForeground = window.Foreground;
        var originalResources = Application.Current.Resources.MergedDictionaries.Count;
        var output = Path.Combine(projectDirectory, "artifacts", "coverage", "ci", "aura");
        Directory.CreateDirectory(output);
        var baseline = RenderAura(window, dispatcher, output, "01-normal-vorher");

        void Activate()
        {
            for (var i = 0; i < 4; i++)
            {
                logo.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                Assert.False(AuraState.Current.IsActive);
            }
            logo.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Sta.Flush(dispatcher);
            Assert.True(AuraState.Current.IsActive);
            Assert.True(off.IsVisible);
            Assert.Same(shell, window.DataContext);
            Assert.Same(emergencyCommand, emergency.Command);
            Assert.True(emergency.IsVisible);
            Assert.Equal(originalResources + 1, Application.Current.Resources.MergedDictionaries.Count);
        }
        void Deactivate()
        {
            off.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Sta.Flush(dispatcher);
            Assert.False(AuraState.Current.IsActive);
            Assert.Equal(Visibility.Collapsed, off.Visibility);
            Assert.Equal(((SolidColorBrush)originalForeground).Color, ((SolidColorBrush)window.Foreground).Color);
            Assert.Equal(originalResources, Application.Current.Resources.MergedDictionaries.Count);
        }

        Activate();
        Assert.IsType<RadialGradientBrush>(window.Background);
        var dark = RenderAura(window, dispatcher, output, "02-aura");
        Assert.False(baseline.SequenceEqual(dark));
        Deactivate();
        var restored = RenderAura(window, dispatcher, output, "03-normal-nachher");
        Assert.True(baseline.SequenceEqual(restored), "Die unveränderte Normalansicht muss nach dem Umschalten pixelgleich sein.");
        // Test the actual simulation entry point, using a native prompt as a deterministic
        // barrier rather than depending on a timer or touching real hardware.
        var loop = new GroupDefinition("loop", "Loop");
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.Operator, "confirm", "Bestätigen"));
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.SetRating, "pass", "Bewertung"));
        shell.Editor.Load(new TestProject(new TestDefinition("Aura simulation", "1",
            new GroupDefinition("init", "Init"), loop, new GroupDefinition("end", "End"))));
        shell.Page = ShellPage.Editor;
        shell.Editor.VisualBlocks = true;
        Sta.Flush(dispatcher);
        Activate();
        RenderAura(window, dispatcher, output, "04-aura-blockansicht");
        VerifyAuraInputControls(dispatcher);
        Deactivate();
        shell.Editor.VisualBlocks = false;
        shell.Page = ShellPage.Operator;
        Sta.Flush(dispatcher);
        RunStatus? Run(bool toggle)
        {
            var running = station.StartSimulationAsync();
            try
            {
                Wait(() => station.ActiveContent?.IsAwaiting == true, dispatcher, "Simulationsdialog fehlt.");
                var prompt = station.ActiveContent!;
                var engine = station.Run;
                Assert.NotNull(engine);
                if (toggle)
                {
                    Activate();
                    Assert.Same(engine, station.Run);
                    Assert.Same(prompt, station.ActiveContent);
                    Assert.True(prompt.IsAwaiting);
                    RenderAura(window, dispatcher, output, "05-aura-simulation");
                    Deactivate();
                    Assert.Same(engine, station.Run);
                    Assert.Same(prompt, station.ActiveContent);
                    Assert.True(prompt.IsAwaiting);
                }
                prompt.Confirm();
                Wait(() => running.IsCompleted, dispatcher, "Simulation nicht abgeschlossen.");
                running.GetAwaiter().GetResult();
                Sta.Flush(dispatcher);
                return station.LastStatus;
            }
            finally
            {
                if (AuraState.Current.IsActive) Deactivate();
                if (!running.IsCompleted) { station.RequestAbort(); Wait(() => running.IsCompleted, dispatcher); }
            }
        }
        var normalResult = Run(false);
        Assert.NotNull(normalResult);
        Assert.Equal(ResultRating.Pass, normalResult.Value.Rating);
        Assert.Equal(normalResult, Run(true));
    }

    private static void VerifyAuraInputControls(Dispatcher dispatcher)
    {
        var combo = new ComboBox { IsEditable = true, ItemsSource = new[] { "A", "B" }, SelectedIndex = 1 };
        var code = new NumberedCodeEditor { Text = "x = 1" };
        var panel = new StackPanel();
        panel.Children.Add(combo); panel.Children.Add(code);
        var host = Sta.ShowHost(panel);
        try
        {
            Sta.Flush(dispatcher);
            combo.ApplyTemplate();
            Assert.Equal("B", combo.SelectedItem);
            var editor = Assert.IsType<TextBox>(combo.Template.FindName("PART_EditableTextBox", combo));
            Assert.Equal(Color.FromRgb(8, 10, 20), ((SolidColorBrush)editor.Background).Color);
            Assert.Equal("x = 1", code.Text);
            var box = Assert.Single(Descendants(code).OfType<TextBox>());
            Assert.Equal(Color.FromRgb(8, 10, 20), ((SolidColorBrush)box.Background).Color);
            combo.IsDropDownOpen = true; Sta.Flush(dispatcher);
            Assert.NotNull(combo.Template.FindName("PART_Popup", combo));
            combo.IsDropDownOpen = false;
            combo.SelectedIndex = 0;
            Assert.Equal("A", combo.SelectedItem);
        }
        finally { host.Close(); Sta.Flush(dispatcher); }
    }

    private static byte[] RenderAura(MainWindow window, Dispatcher dispatcher, string output, string fileName)
    {
        // Freeze the test's clock display for screenshot comparisons; production is unchanged.
        Assert.IsType<TextBlock>(window.FindName("ClockText")).Text = "Mo, 28.12.2026   12:00";
        window.UpdateLayout();
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        content.UpdateLayout();
        var width = (int)Math.Ceiling(content.ActualWidth);
        var height = (int)Math.Ceiling(content.ActualHeight);
        Assert.True(width > 1000 && height > 500);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(output, fileName + ".png"))) encoder.Save(stream);
        var bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        return bytes;
    }
}
