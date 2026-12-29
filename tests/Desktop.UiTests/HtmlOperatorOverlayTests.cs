using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using Testumgebung.Contracts;
using Testumgebung.Desktop.Views;
using Testumgebung.Desktop.Themes;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Desktop.UiTests;

public sealed class HtmlOperatorOverlayTests
{
    private sealed class FakeHost(ContentControl surface) : IOperatorViewHost
    {
        public bool IsRuntimeAvailable => true;
        public bool Disposed { get; private set; }
        public UIElement? Input => surface.Content as UIElement;
        public bool InputEnabled => surface.IsEnabled;
        public bool LayoutIsKeyboardTarget => surface.Focusable || surface.IsTabStop;
        public event EventHandler<OperatorViewMessageEventArgs>? MessageReceived { add { } remove { } }
        public event EventHandler<OperatorViewFailureEventArgs>? Failed;
        public Task OpenAsync(OperatorViewDefinition definition, CancellationToken cancellationToken = default)
        {
            surface.Content = new TextBlock { Text = definition.Name };
            return Task.CompletedTask;
        }
        public void SendJson(string json) { }
        public void SetVisible(bool visible) { }
        public void Fail() => Failed?.Invoke(this, new OperatorViewFailureEventArgs("RenderProcessUnresponsive"));
        public void Close() => surface.Content = null;
        public void Dispose() { Close(); Disposed = true; }
    }

    [Fact]
    public void Trace_status_is_native_and_visible_in_html_overlay()
    {
        Sta.Run(dispatcher =>
        {
            var directory = System.IO.Directory.CreateTempSubdirectory("a2-html-");
            var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
            var definition = new TestDefinition("HTML", "1", new("init", "Init"),
                new GroupDefinition("loop", "Loop").Add(wait), new("fin", "Ende"));
            definition.OperatorViews.Add(new("view", [new("index.html", [])]));
            definition.ProgramOperatorView = "view";
            var project = new TestProject(definition);
            var station = new StationViewModel("P1", () => project, new ResourceManager(),
                new WpfUiDispatcher(dispatcher), clock: SystemClock.Instance, operatorViewRuntimeAvailable: () => true,
                canRecordTrace: () => true) { TraceDirectory = directory.FullName };
            station.RecordNextRun = true;
            FakeHost? host = null;
            var overlay = new HtmlOperatorOverlay(surface => host = new FakeHost(surface)) { DataContext = station };
            var grid = new Grid();
            grid.Children.Add(overlay);
            var window = Sta.ShowHost(grid);
            var run = station.StartSimulationAsync();
            try
            {
                Until(dispatcher, () => overlay.Visibility == Visibility.Visible && station.IsRecording);
                Assert.NotNull(host);
                Assert.False(host.LayoutIsKeyboardTarget);
                var bar = Assert.IsType<DockPanel>(overlay.Children[0]);
                var state = Assert.Single(bar.Children.OfType<StackPanel>());
                var status = Assert.Single(state.Children.OfType<RunTraceStatusPanel>());
                var content = Assert.IsType<StackPanel>(status.Content);
                var label = Assert.Single(content.Children.OfType<TextBlock>());
                Assert.Equal("● Aufzeichnung", label.Text);
                Assert.Equal(Visibility.Visible, label.Visibility);
                Assert.Equal(station.ActiveTraceFile, label.ToolTip);
            }
            finally
            {
                station.RequestAbort();
                Until(dispatcher, () => run.IsCompleted && !station.IsRecording);
                window.Close();
                directory.Delete(recursive: true);
            }
        });
    }

    [Fact]
    public void Native_fallback_and_reload_do_not_stop_simulated_run()
    {
        Sta.Run(dispatcher =>
        {
            var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
            var definition = new TestDefinition("HTML", "1", new("init", "Init"),
                new GroupDefinition("loop", "Loop").Add(wait), new("fin", "Ende"));
            definition.OperatorViews.Add(new("view", [new("index.html", [])]));
            definition.ProgramOperatorView = "view";
            var project = new TestProject(definition);
            var station = new StationViewModel("P1", () => project, new ResourceManager(),
                new WpfUiDispatcher(dispatcher), clock: SystemClock.Instance, operatorViewRuntimeAvailable: () => true);
            var hosts = new List<FakeHost>();
            var promptPanel = new TextBlock { Text = "Native prompt" };
            var overlay = new HtmlOperatorOverlay(surface => { var host = new FakeHost(surface); hosts.Add(host); return host; },
                createPrompt: () => promptPanel)
                { DataContext = station };
            var grid = new Grid();
            grid.Children.Add(new TextBlock { Text = "Native Standardansicht" });
            grid.Children.Add(overlay);
            var window = Sta.ShowHost(grid);
            Task? run = null;
            try
            {
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                run = station.StartSimulationAsync();
                Until(dispatcher, () => hosts.Count == 1 && station.IsRunning);
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                var renderer = hosts[0];
                var originalRendererInput = renderer.Input;
                var originalAura = AuraState.Current.IsActive;
                try
                {
                    AuraState.Current.SetActive(!originalAura);
                    Sta.Flush(dispatcher);
                    Assert.Same(renderer, Assert.Single(hosts));
                    Assert.Same(originalRendererInput, renderer.Input);
                    Assert.False(renderer.Disposed);
                    Assert.True(station.IsRunning);
                }
                finally { AuraState.Current.SetActive(originalAura); }
                hosts[0].Fail();
                Assert.True(hosts[0].Disposed);
                Assert.True(station.IsRunning);
                Assert.Contains(station.Protocol, entry => entry.Text == "HTML-Ansicht nicht verfügbar");
                var bar = Assert.IsType<DockPanel>(overlay.Children[0]);
                var reload = bar.Children.OfType<Button>().Single(button => (string)button.Content == "Ansicht neu laden");
                Assert.Equal(Visibility.Visible, reload.Visibility);
                reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, hosts.Count);
                Assert.True(station.IsRunning);
                var information = new OperatorContentViewModel(new OperatorPrompt(OperatorPromptKind.Instruction, "Persistent",
                    WaitForAnswer: false, DisplayMode: OperatorDisplayMode.UntilGroupEnd));
                station.Contents.Add(information);
                var informationPanel = Assert.Single(overlay.Children.OfType<HtmlOperatorInformationPanel>());
                Assert.Equal(Visibility.Visible, informationPanel.Visibility);
                Assert.True(hosts[1].InputEnabled);

                using var cancelPrompt = new CancellationTokenSource();
                var answer = ((IOperatorInterface)station).AskAsync("test", new OperatorPrompt(OperatorPromptKind.Instruction,
                    "Native", DisplayMode: OperatorDisplayMode.UntilGroupEnd) { DisplayId = "test-prompt" }, cancelPrompt.Token);
                try
                {
                    Until(dispatcher, () => station.Contents.Any(content => content.IsAwaiting));
                    var prompt = Assert.Single(station.Contents, content => content.IsAwaiting);
                    Assert.Equal(Visibility.Visible, promptPanel.Visibility);
                    Assert.False(hosts[1].InputEnabled);
                    Assert.False(hosts[1].Disposed);
                    Assert.True(station.IsRunning);
                    Assert.Equal(new[] { prompt }, Assert.IsAssignableFrom<IReadOnlyList<OperatorContentViewModel>>(promptPanel.DataContext));

                    prompt.Confirm();
                    Until(dispatcher, () => answer.IsCompleted && promptPanel.Visibility == Visibility.Collapsed);
                    Assert.Equal(true, answer.GetAwaiter().GetResult());
                    Assert.Contains(prompt, station.Contents);
                    Assert.True(prompt.IsAnswered);
                    Assert.True(hosts[1].InputEnabled);
                    Assert.False(hosts[1].Disposed);
                    Assert.Equal(Visibility.Visible, informationPanel.Visibility);
                    Assert.Equal(new[] { information }, Assert.IsAssignableFrom<IReadOnlyList<OperatorContentViewModel>>(informationPanel.DataContext));
                }
                finally { cancelPrompt.Cancel(); }
                station.Contents.Remove(information);
                Assert.Equal(Visibility.Collapsed, informationPanel.Visibility);
                Assert.True(hosts[1].InputEnabled);
                grid.Visibility = Visibility.Collapsed;
                Sta.Flush(dispatcher);
                Assert.True(hosts[1].Disposed);
                Assert.True(station.IsRunning);
                grid.Visibility = Visibility.Visible;
                Until(dispatcher, () => hosts.Count == 3);
                window.UpdateLayout();
                Sta.Flush(dispatcher);
                var input = Assert.IsAssignableFrom<UIElement>(hosts[2].Input);
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(overlay)!, Environment.TickCount, Key.Escape)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                input.RaiseEvent(key);
                Assert.True(key.Handled);
                Until(dispatcher, () => run.IsCompleted && station.LastStatus is not null);
                Assert.True(station.LastStatus!.Value.OperatorAbort);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.True(hosts[2].Disposed);
            }
            finally
            {
                if (run is not null && !run.IsCompleted)
                {
                    station.RequestAbort();
                    Until(dispatcher, () => run.IsCompleted);
                }
                window.Close();
            }
        });
    }

    [Fact]
    public void Normal_abort_with_retained_html_program_shows_native_exit_prompt()
    {
        Sta.Run(dispatcher =>
        {
            var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait",
                parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
            var confirm = BlockCatalog.Default.Create(BlockCatalog.Operator, "confirm");
            var definition = new TestDefinition("HTML exit", "1", new("init", "Init"),
                new GroupDefinition("loop", "Loop").Add(wait), new GroupDefinition("fin", "Ende").Add(confirm));
            definition.OperatorViews.Add(new("view", [new("index.html", [])]));
            definition.ProgramOperatorView = "view";
            var project = new TestProject(definition);
            var station = new StationViewModel("P1", () => project, new ResourceManager(),
                new WpfUiDispatcher(dispatcher), clock: SystemClock.Instance, operatorViewRuntimeAvailable: () => true);
            FakeHost? host = null;
            var overlay = new HtmlOperatorOverlay(surface => host = new FakeHost(surface)) { DataContext = station };
            var grid = new Grid(); grid.Children.Add(overlay);
            var window = Sta.ShowHost(grid);
            var run = station.StartSimulationAsync();
            try
            {
                Until(dispatcher, () => host is not null && station.IsRunning && station.CurrentHtmlOperatorDisplay is not null);
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                station.RequestAbort();
                Until(dispatcher, () => station.IsAborting && station.ActiveContent?.IsAwaiting == true);
                Assert.NotNull(station.CurrentHtmlOperatorDisplay);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.True(host!.Disposed);
                Assert.NotNull(station.Run!.PendingExitOperatorWaitId);
                station.ActiveContent!.Confirm();
                Until(dispatcher, () => run.IsCompleted);
            }
            finally
            {
                if (!run.IsCompleted)
                {
                    station.RequestAbort();
                    Until(dispatcher, () => run.IsCompleted);
                }
                window.Close();
            }
        });
    }

    [Fact]
    public void Locked_place_releases_web_host_and_keeps_only_native_safety_panel()
    {
        Sta.Run(dispatcher =>
        {
            var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait",
                parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
            var definition = new TestDefinition("HTML safety", "1", new("init", "Init"),
                new GroupDefinition("loop", "Loop").Add(wait), new("fin", "Ende"));
            definition.OperatorViews.Add(new("view", [new("index.html", [])]));
            definition.ProgramOperatorView = "view";
            var project = new TestProject(definition);
            var station = new StationViewModel("P1", () => project, new ResourceManager(),
                new WpfUiDispatcher(dispatcher), clock: SystemClock.Instance, operatorViewRuntimeAvailable: () => true);
            FakeHost? host = null;
            var nativeSafety = new TextBlock { Text = "Native safety and acknowledgement" };
            var overlay = new HtmlOperatorOverlay(surface => host = new FakeHost(surface), createSafety: () => nativeSafety)
                { DataContext = station };
            var grid = new Grid();
            grid.Children.Add(overlay);
            var window = Sta.ShowHost(grid);
            var run = station.StartSimulationAsync();
            try
            {
                Until(dispatcher, () => host is not null && station.IsRunning);
                station.BlockForApplicationShutdown();
                Sta.Flush(dispatcher);
                Assert.True(host!.Disposed);
                Assert.True(station.IsRunning);
                Assert.Equal(Visibility.Visible, overlay.Visibility);
                Assert.Equal(Visibility.Collapsed, overlay.Children[0].Visibility);
                Assert.True(nativeSafety.IsVisible);
            }
            finally
            {
                station.RequestAbort();
                Until(dispatcher, () => run.IsCompleted);
                window.Close();
            }
        });
    }

    private static void Until(Dispatcher dispatcher, Func<bool> done)
    {
        if (done()) return;
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
        Assert.True(done());
    }
}
