using System.Diagnostics;
using Testumgebung.Desktop.Controls;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Themes;
using Testumgebung.Desktop.Views;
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
        var baselineView = Assert.Single(Descendants(window).OfType<OperatorView>());
        var normalTable = Assert.IsType<DataGrid>(baselineView.FindName("NormalMeasurementTable"));
        var auraTable = Assert.IsType<DataGrid>(baselineView.FindName("AuraMeasurementTable"));
        Assert.Same(station.Measurements, normalTable.ItemsSource);
        Assert.Same(station.Measurements, auraTable.ItemsSource);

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
        Assert.False(normalTable.IsVisible);
        Assert.True(auraTable.IsVisible);
        Deactivate();
        var restored = RenderAura(window, dispatcher, output, "03-normal-nachher");
        Assert.True(normalTable.IsVisible);
        Assert.False(auraTable.IsVisible);
        // Test the actual simulation entry point, using a native prompt as a deterministic
        // barrier rather than depending on a timer or touching real hardware.
        var loop = new GroupDefinition("loop", "Loop");
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.Measure, "current", "Strom",
            new Dictionary<string, string> { ["Ressource"] = "I", ["Einheit"] = "A", ["Untergrenze"] = "1", ["Obergrenze"] = "3" }));
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.Measure, "voltage", "Spannung",
            new Dictionary<string, string> { ["Ressource"] = "U", ["Einheit"] = "V", ["Untergrenze"] = "220", ["Obergrenze"] = "240" }));
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.Operator, "confirm", "Bestätigen"));
        loop.Children.Add(BlockCatalog.Default.Create(BlockCatalog.SetRating, "pass", "Bewertung"));
        var simulation = new TestProject(new TestDefinition("Aura simulation", "1",
            new GroupDefinition("init", "Init"), loop, new GroupDefinition("end", "End")));
        simulation.Simulation.Add(new("I", "current", "A", 2));
        simulation.Simulation.Add(new("U", "voltage", "V", 230));
        shell.Editor.Load(simulation);
        shell.Page = ShellPage.Editor;
        shell.Editor.VisualBlocks = true;
        Sta.Flush(dispatcher);
        Activate();
        RenderAura(window, dispatcher, output, "04-aura-blockansicht");
        VerifyAuraInputControls(dispatcher);
        VerifyAuraTabsAndScrollBars(dispatcher);
        Deactivate();
        VerifyAuraExpressionEditors(dispatcher, Activate, Deactivate);
        VerifyAuraScanLayout(dispatcher, Activate, Deactivate, output);
        VerifyAuraCurves(dispatcher, Activate, Deactivate, output);
        VerifyAuraEditor(window, dispatcher, Activate, Deactivate, output);
        VerifyAuraLibrary(window, dispatcher, Activate, Deactivate, output);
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
                    var operatorView = Assert.Single(Descendants(window).OfType<OperatorView>());
                    var confirmButton = Assert.Single(Descendants(operatorView).OfType<Button>(), b => ReferenceEquals(b.Command, prompt.ConfirmCommand));
                    var htmlOverlay = Assert.Single(Descendants(operatorView).OfType<HtmlOperatorOverlay>());
                    Activate();
                    Assert.Same(confirmButton, Assert.Single(Descendants(operatorView).OfType<Button>(), b => ReferenceEquals(b.Command, prompt.ConfirmCommand)));
                    Assert.Same(htmlOverlay, Assert.Single(Descendants(operatorView).OfType<HtmlOperatorOverlay>()));
                    Assert.Same(engine, station.Run);
                    Assert.Same(prompt, station.ActiveContent);
                    Assert.True(prompt.IsAwaiting);
                    VerifyAuraOperatorDashboard(window, dispatcher, station, prompt);
                    RenderAura(window, dispatcher, output, "05-aura-simulation");
                    Deactivate();
                    Assert.Same(confirmButton, Assert.Single(Descendants(operatorView).OfType<Button>(), b => ReferenceEquals(b.Command, prompt.ConfirmCommand)));
                    Assert.Same(htmlOverlay, Assert.Single(Descendants(operatorView).OfType<HtmlOperatorOverlay>()));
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
        VerifyAuraRemainingPages(window, dispatcher, Activate, Deactivate, output);
        // Collect the running-simulation and scanner evidence even if the earlier screenshot differs.
        Assert.True(baseline.SequenceEqual(restored), "Die unveränderte Normalansicht muss nach dem Umschalten pixelgleich sein.");
    }

    private static void VerifyAuraExpressionEditors(Dispatcher dispatcher, Action activate, Action deactivate)
    {
        // Use the real templates, including their transparent label button, not just
        // the palette dictionary. Both existing editors must update without recreation.
        var cases = new (string Source, VisualExpressionKind Kind, string Light, string Dark)[]
        {
            ("", VisualExpressionKind.Empty, "#EEF2F7", "#263540"),
            ("\"abc\"", VisualExpressionKind.Text, "#F1E3FF", "#372A52"),
            ("true", VisualExpressionKind.Boolean, "#D7F3D9", "#213B31"),
            ("X", VisualExpressionKind.Variable, "#FFE3B8", "#443721"),
            ("1", VisualExpressionKind.Number, "#D8EBFF", "#203B50"),
            ("1 < 2", VisualExpressionKind.Binary, "#D7F3D9", "#213B31"),
        };
        foreach (var item in cases)
        {
            var model = new ExpressionBuilderViewModel(item.Source, [new ExpressionVariable("X", VarType.Int, "Test")]);
            Assert.Equal(item.Kind, model.Root.Kind);
            Assert.Equal(item.Light, model.Root.Color);
            var inline = new InlineExpressionEditor(model, () => item.Source, _ => { }, () => true, () => { });
            var host = Sta.ShowHost(inline);
            host.Width = 960; host.Height = 700;
            var dialog = new ExpressionBuilderWindow(model, () => item.Source, _ => { }, "Ausdruck")
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                dialog.Show();
                Sta.Flush(dispatcher);
                var elements = new FrameworkElement[] { inline, dialog };
                var normal = elements.Select(view => ExpressionBlockColors(view, model.Root)).ToArray();
                var light = (Color)ColorConverter.ConvertFromString(item.Light);
                var dark = (Color)ColorConverter.ConvertFromString(item.Dark);
                foreach (var colors in normal) Assert.Equal(light, colors.Background);
                activate();
                Sta.Flush(dispatcher);
                foreach (var view in elements)
                {
                    Assert.Same(model, view.DataContext);
                    var colors = ExpressionBlockColors(view, model.Root);
                    Assert.Equal(dark, colors.Background);
                    Assert.True(AuraContrast(colors.Label, colors.Background) >= 4.5, "Blockname hat zu geringen Kontrast.");
                    Assert.True(AuraContrast(colors.Type, colors.Background) >= 4.5, "Blocktyp hat zu geringen Kontrast.");
                }
                deactivate();
                Sta.Flush(dispatcher);
                for (var i = 0; i < elements.Length; i++)
                    Assert.Equal(normal[i], ExpressionBlockColors(elements[i], model.Root));
            }
            finally
            {
                if (AuraState.Current.IsActive) deactivate();
                dialog.Close(); host.Close(); Sta.Flush(dispatcher);
            }
        }
    }

    private static (Color Background, Color Label, Color Type) ExpressionBlockColors(FrameworkElement view, VisualExpressionNode node)
    {
        view.UpdateLayout();
        // Template-supplied values are not local dependency-property values.
        // Locate the rendered node like SelectExpressionNode, then walk its actual visual parents.
        var label = Assert.Single(Descendants(view).OfType<Button>(), b => ReferenceEquals(b.DataContext, node) && b.Content?.ToString() == node.Label);
        var header = Assert.IsType<DockPanel>(VisualTreeHelper.GetParent(label));
        var stack = Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(header));
        var block = Assert.IsType<Border>(VisualTreeHelper.GetParent(stack));
        Assert.Same(node, block.DataContext);
        Assert.True(block.AllowDrop);
        var type = Assert.Single(header.Children.OfType<TextBlock>());
        Assert.Equal(node.Label, label.Content);
        Assert.Equal(node.TypeText, type.Text);
        Assert.Equal(Colors.Transparent, Assert.IsType<SolidColorBrush>(label.Background).Color);
        return (Assert.IsType<SolidColorBrush>(block.Background).Color,
            Assert.IsType<SolidColorBrush>(label.Foreground).Color,
            Assert.IsType<SolidColorBrush>(type.Foreground).Color);
    }

    private static double AuraContrast(Color a, Color b)
    {
        static double Linear(byte value)
        {
            var part = value / 255.0;
            return part <= 0.04045 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        var first = Luminance(a); var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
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

    private static void VerifyAuraTabsAndScrollBars(Dispatcher dispatcher)
    {
        var tabs = new TabControl();
        var first = new TabItem { Header = "_Protokoll", Content = "A" };
        var second = new TabItem { Header = "_Debug", Content = "B" };
        tabs.Items.Add(first); tabs.Items.Add(second);
        tabs.SelectedIndex = 0;
        var vertical = new ScrollBar { Orientation = Orientation.Vertical, Height = 90, Maximum = 100, ViewportSize = 10, Value = 50 };
        var horizontal = new ScrollBar { Orientation = Orientation.Horizontal, Width = 90, Maximum = 100, ViewportSize = 10, Value = 50 };
        var viewer = new ScrollViewer
        {
            Width = 100, Height = 80, Content = new Border { Width = 300, Height = 300 },
            HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
        };
        var panel = new StackPanel();
        panel.Children.Add(tabs); panel.Children.Add(vertical); panel.Children.Add(horizontal); panel.Children.Add(viewer);
        var host = Sta.ShowHost(panel);
        try
        {
            Sta.Flush(dispatcher);
            Assert.Equal("A", tabs.SelectedContent);
            var active = Assert.IsType<Border>(first.Template.FindName("HeaderBorder", first));
            Assert.Equal(Color.FromRgb(29, 63, 73), ((SolidColorBrush)active.Background).Color);
            tabs.SelectedIndex = 1;
            Sta.Flush(dispatcher);
            Assert.Equal("B", tabs.SelectedContent);
            Assert.Equal(Color.FromRgb(29, 63, 73), ((SolidColorBrush)Assert.IsType<Border>(
                second.Template.FindName("HeaderBorder", second)).Background).Color);

            VerifyAuraTrack(vertical, ScrollBar.PageUpCommand, ScrollBar.PageDownCommand, true);
            VerifyAuraTrack(horizontal, ScrollBar.PageLeftCommand, ScrollBar.PageRightCommand, false);

            viewer.ApplyTemplate();
            var attachedVertical = Assert.IsType<ScrollBar>(viewer.Template.FindName("PART_VerticalScrollBar", viewer));
            var attachedHorizontal = Assert.IsType<ScrollBar>(viewer.Template.FindName("PART_HorizontalScrollBar", viewer));
            attachedVertical.ApplyTemplate(); attachedHorizontal.ApplyTemplate();
            Assert.IsType<Track>(attachedVertical.Template.FindName("PART_Track", attachedVertical));
            Assert.IsType<Track>(attachedHorizontal.Template.FindName("PART_Track", attachedHorizontal));
            viewer.ScrollToVerticalOffset(40);
            viewer.ScrollToHorizontalOffset(30);
            Sta.Flush(dispatcher);
            Assert.Equal(40, viewer.VerticalOffset);
            Assert.Equal(30, viewer.HorizontalOffset);
            Assert.Equal(viewer.VerticalOffset, attachedVertical.Value);
            Assert.Equal(viewer.HorizontalOffset, attachedHorizontal.Value);
        }
        finally { host.Close(); Sta.Flush(dispatcher); }
    }

    private static void VerifyAuraTrack(ScrollBar bar, RoutedCommand decrease, RoutedCommand increase, bool reversed)
    {
        bar.ApplyTemplate();
        var track = Assert.IsType<Track>(bar.Template.FindName("PART_Track", bar));
        Assert.Equal(bar.Orientation, track.Orientation);
        Assert.Equal(reversed, track.IsDirectionReversed);
        Assert.Same(decrease, track.DecreaseRepeatButton.Command);
        Assert.Same(increase, track.IncreaseRepeatButton.Command);
        Assert.Equal(Color.FromRgb(8, 10, 20), ((SolidColorBrush)bar.Background).Color);
        Assert.Equal(bar.Value, track.Value);
        bar.Value = 75;
        Assert.Equal(75, track.Value);
        bar.LargeChange = 10;
        increase.Execute(null, bar);
        Assert.Equal(85, bar.Value);
        decrease.Execute(null, bar);
        Assert.Equal(75, bar.Value);
    }

    private static byte[] RenderAura(MainWindow window, Dispatcher dispatcher, string output, string fileName, int scale = 1)
    {
        // Freeze the test's clock display for screenshot comparisons; production is unchanged.
        Assert.IsType<TextBlock>(window.FindName("ClockText")).Text = "Mo, 28.12.2026   12:00";
        window.UpdateLayout();
        var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        content.UpdateLayout();
        var width = (int)Math.Ceiling(content.ActualWidth * scale);
        var height = (int)Math.Ceiling(content.ActualHeight * scale);
        Assert.True(width > 1000 && height > 500);
        var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(output, fileName + ".png"))) encoder.Save(stream);
        var bytes = new byte[width * height * 4];
        bitmap.CopyPixels(bytes, width * 4, 0);
        return bytes;
    }
}
