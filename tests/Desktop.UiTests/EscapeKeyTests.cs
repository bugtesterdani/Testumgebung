using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Engine;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.ViewModels;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.Releases;

namespace Testumgebung.Desktop.UiTests;

public sealed class EscapeKeyTests
{
    private sealed class ProbeDispatcher(Dispatcher dispatcher, ManualResetEventSlim posted) : IUiDispatcher
    {
        private readonly WpfUiDispatcher _ui = new(dispatcher);
        public void Post(Action action) => _ui.Post(action);
        public void PostBackground(Action action) => _ui.PostBackground(action);
        public void PostBackground(Action action, TimeSpan delay) => _ui.PostBackground(action, delay);
        public void PostInput(Action action) { _ui.PostInput(action); posted.Set(); }
    }

    [Fact]
    public void ShortEscapeFromIndependentThreadStopsRunDespiteStarvedInput() => Sta.Run(dispatcher =>
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var exited = new ManualResetEventSlim(); using var posted = new ManualResetEventSlim();
        using var hook = new EscapeKeyHook(() => true, TimeProvider.System);
        var directory = Path.Combine(Path.GetTempPath(), "escape-diagnosis-" + Guid.NewGuid().ToString("N"));
        var step = new StepDefinition("hang", "Messung", new DelegateAction(_ =>
        { entered.Set(); release.Wait(); exited.Set(); return Task.FromResult(StepOutcome.Pass()); }));
        var definition = new TestDefinition("ESC", "1", new("init", "Init"), new GroupDefinition("loop", "Loop").Add(step), new("fin", "Ende"));
        var coordinator = new StationCoordinator(new StationSetup { Stations = [new() { Name = "A" }] }, new Testumgebung.Hardware.ResourceManager());
        var shell = new ShellViewModel(new ProbeDispatcher(dispatcher, posted), project: new TestProject(definition), stations: coordinator);
        var run = new TestRun(definition, new() { EmergencyRegistry = coordinator.EmergencyRuns, StationName = "A",
            EmergencyStop = new() { OberflaecheOhneAntwort = 10, JeGeraet = 1, Gesamtbudget = 3, GnadenfristProzesse = 0 } });
        var running = run.RunAsync();
        var keyThreadStarted = false;
        var keyThread = new Thread(() =>
        {
            if (!posted.Wait(TimeSpan.FromSeconds(4))) return;
            Thread.Sleep(1150);
            hook.RecordKey(0x1B, 0x100); hook.RecordKey(0x1B, 0x101);
        }) { IsBackground = true };
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
            shell.StartSafetyWatchdog(directory, hook); keyThread.Start(); keyThreadStarted = true;
            var elapsed = Stopwatch.StartNew();
            void Flood()
            {
                if (!shell.Emergency.IsActive && elapsed.Elapsed < TimeSpan.FromSeconds(6))
                    dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Flood);
            }
            dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)Flood);
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Assert.Equal(EmergencyTrigger.Escape, shell.Emergency.Cause?.Trigger);
            Assert.Equal("ESC bei blockierter Oberfläche", shell.Emergency.Cause?.Message);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(shell.Emergency.Completion!.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(running.GetAwaiter().GetResult().OperatorAbort);
            Sta.Flush(dispatcher);
            Assert.Contains("ESC bei blockierter Oberfläche", shell.SelectedStation.EmergencyText);
            Assert.Single(Directory.GetFiles(directory, "notabschaltung-*.json"));
        }
        finally
        {
            shell.StopSafetyWatchdog(); posted.Set();
            if (keyThreadStarted) Assert.True(keyThread.Join(TimeSpan.FromSeconds(5)));
            release.Set(); Assert.True(exited.Wait(TimeSpan.FromSeconds(3)));
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    });

    private static void Key(UIElement target, Key key = System.Windows.Input.Key.Escape)
    {
        var source = PresentationSource.FromVisual(target)!;
        var timestamp = Environment.TickCount;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, timestamp, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled) return;
        // KeyboardDevice.PostProcessInput creates a NEW event object for the bubbling stage.
        var bubble = new KeyEventArgs(Keyboard.PrimaryDevice, source, timestamp, key) { RoutedEvent = Keyboard.KeyDownEvent };
        target.RaiseEvent(bubble);
    }
    private static void Until(Dispatcher dispatcher, Func<bool> done)
    {
        var elapsed = Stopwatch.StartNew();
        while (!done() && elapsed.Elapsed < TimeSpan.FromSeconds(8))
        {
            Sta.Flush(dispatcher);
            Thread.Sleep(5);
        }
        Assert.True(done());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChildHandledEscapeHasPriorityAndUnconsumedEscapeAborts(bool preview) => Sta.Run(dispatcher =>
    {
        var box = new TextBox(); var window = Sta.ShowHost(box); var aborts = 0;
        using var behavior = new EscapeAbortBehavior(window, () => () => aborts++, () => true);
        KeyEventHandler handled = (_, args) => args.Handled = true;
        try
        {
            if (preview) box.PreviewKeyDown += handled; else box.KeyDown += handled;
            Key(box); Sta.Flush(dispatcher); Assert.Equal(0, aborts);
            if (preview) box.PreviewKeyDown -= handled; else box.KeyDown -= handled;
            Key(box); Sta.Flush(dispatcher); Assert.Equal(1, aborts);
            Key(box, System.Windows.Input.Key.F2); Sta.Flush(dispatcher); Assert.Equal(1, aborts);
            window.KeyDown += handled; Key(box); Sta.Flush(dispatcher); Assert.Equal(1, aborts);
            window.KeyDown -= handled;
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("combo")]
    [InlineData("popup")]
    [InlineData("context")]
    [InlineData("detached")]
    public void PopupOpenAtPreviewSuppressesAbortEvenWhenEscapeClosesIt(string kind) => Sta.Run(dispatcher =>
    {
        var box = new TextBox(); var combo = new ComboBox { ItemsSource = new[] { "A", "B" } };
        var popup = new Popup { Child = new Border { Width = 20, Height = 20 }, PlacementTarget = box, StaysOpen = true };
        var context = new ContextMenu { ItemsSource = new[] { "Eintrag" } }; box.ContextMenu = context;
        var panel = new StackPanel(); panel.Children.Add(box); panel.Children.Add(combo);
        if (kind != "detached") panel.Children.Add(popup);
        var window = Sta.ShowHost(panel); var aborts = 0;
        using var behavior = new EscapeAbortBehavior(window, () => () => aborts++, () => true);
        try
        {
            if (kind == "combo") combo.IsDropDownOpen = true;
            if (kind is "popup" or "detached") popup.IsOpen = true;
            if (kind == "context") { context.PlacementTarget = box; context.IsOpen = true; }
            box.KeyDown += (_, _) => { combo.IsDropDownOpen = false; popup.IsOpen = false; context.IsOpen = false; };
            Key(box); Sta.Flush(dispatcher);
            Assert.Equal(0, aborts);
        }
        finally { combo.IsDropDownOpen = false; popup.IsOpen = false; context.IsOpen = false; window.Close(); }
    });

    [Fact]
    public void CaptureTargetsFindOpenPopupAncestorsThroughLogicalAndVisualParents() => Sta.Run(dispatcher =>
    {
        var anchor = new TextBox(); var window = Sta.ShowHost(anchor);
        var target = new TextBox(); var content = new StackPanel(); content.Children.Add(target);
        var popup = new Popup { PlacementTarget = anchor, Child = content, StaysOpen = true, IsOpen = true };
        try
        {
            Sta.Flush(dispatcher);
            Assert.True(EscapeAbortBehavior.HasPopupAncestor(target));
            popup.IsOpen = false;
            Assert.False(EscapeAbortBehavior.HasPopupAncestor(target));
            var visualRoot = new ContainerVisual(); var visualChild = new DrawingVisual(); visualRoot.Children.Add(visualChild);
            Assert.False(EscapeAbortBehavior.HasPopupAncestor(visualChild));
            var root3D = new ModelVisual3D(); var child3D = new ModelVisual3D(); root3D.Children.Add(child3D);
            Assert.False(EscapeAbortBehavior.HasPopupAncestor(child3D));
            Assert.False(EscapeAbortBehavior.HasPopupAncestor(new DependencyObject()));
            Assert.False(EscapeAbortBehavior.HasPopupAncestor(null));
        }
        finally { popup.IsOpen = false; window.Close(); }
    });

    [Fact]
    public void ModalDialogEscapeClosesOnlyDialog() => Sta.Run(dispatcher =>
    {
        var box = new TextBox(); var main = Sta.ShowHost(box); var aborts = 0;
        using var behavior = new EscapeAbortBehavior(main, () => () => aborts++, () => true);
        var button = new Button { Content = "Abbrechen", IsCancel = true };
        var dialog = new Window { Owner = main, Content = button, Width = 150, Height = 100, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        // A dialog's normal ESC action runs in its own route, never the main-window route.
        dialog.KeyDown += (_, args) => { if (args.Key == System.Windows.Input.Key.Escape) { args.Handled = true; dialog.DialogResult = false; } };
        dialog.Loaded += (_, _) => dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Key(button)));
        try { Assert.False(dialog.ShowDialog()); Sta.Flush(dispatcher); Assert.Equal(0, aborts); }
        finally { dialog.Close(); main.Close(); }
    });

    [Theory]
    [InlineData("foreign")]
    [InlineData("lost-focus")]
    [InlineData("disabled")]
    [InlineData("dispose")]
    [InlineData("no-run")]
    public void IneligibleAndDeferredCancelledEscapeDoesNothing(string reason) => Sta.Run(dispatcher =>
    {
        var box = new TextBox(); var window = Sta.ShowHost(box); var aborts = 0;
        var foreground = reason != "foreign";
        using var behavior = new EscapeAbortBehavior(window, () => reason == "no-run" ? null : () => aborts++, () => foreground);
        try
        {
            if (reason == "disabled") window.IsEnabled = false;
            Key(box);
            if (reason == "lost-focus") foreground = false;
            if (reason == "dispose") behavior.Dispose();
            Sta.Flush(dispatcher);
            Assert.Equal(0, aborts);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ActiveRunAbortsCapturedStationWhileEditorAndIdleDoNothing() => Sta.Run(dispatcher =>
    {
        var wait = BlockCatalog.Default.Create(BlockCatalog.Wait, "wait", parameters: new Dictionary<string, string> { ["Dauer"] = "60000" });
        var project = new TestProject(new TestDefinition("ESC", "1", new("init", "Init"), new GroupDefinition("loop", "Loop").Add(wait), new("fin", "Ende")));
        var setup = StationSetup.Default(project, 2);
        var coordinator = new StationCoordinator(setup, new Testumgebung.Hardware.ResourceManager());
        var identity = IdentityServices.Simulated(() => "ESC-Test");
        Assert.True(identity.Session.SignInAsync().GetAwaiter().GetResult());
        var shell = new ShellViewModel(new WpfUiDispatcher(dispatcher), project: project, clock: SystemClock.Instance, stations: coordinator, identity: identity);
        var a = shell.Stations[0]; var b = shell.Stations[1];
        Assert.Null(shell.CaptureEscapeAbort());
        var first = a.StartSimulationAsync(); var second = b.StartSimulationAsync();
        var box = new TextBox(); var window = Sta.ShowHost(box);
        using var behavior = new EscapeAbortBehavior(window, shell.CaptureEscapeAbort, () => true);
        try
        {
            Until(dispatcher, () => a.IsRunning && b.IsRunning && a.RunTask is not null && b.RunTask is not null);
            shell.Page = ShellPage.Editor; Assert.Equal(ShellPage.Editor, shell.Page);
            Key(box); Sta.Flush(dispatcher); Assert.False(a.IsAborting);
            shell.Page = ShellPage.Operator; shell.SelectedStation = a;
            Key(box); shell.SelectedStation = b;
            Until(dispatcher, () => first.IsCompleted && a.LastStatus is not null);
            Assert.True(a.LastStatus!.Value.OperatorAbort);
            Assert.True(b.IsRunning); Assert.False(b.IsAborting);
        }
        finally { a.RequestAbort(); b.RequestAbort(); Until(dispatcher, () => first.IsCompleted && second.IsCompleted); window.Close(); }
    });

    [Fact]
    public void StaTeardownDisposesUnclosedPopupSourcesOnTheirOwningThread()
    {
        var disposed = false;
        Sta.Run(dispatcher =>
        {
            var box = new TextBox(); Sta.ShowHost(box);
            var popup = new Popup { PlacementTarget = box, Child = new Border { Width = 20, Height = 20 }, IsOpen = true };
            Sta.Flush(dispatcher);
            var source = Assert.IsType<HwndSource>(PresentationSource.FromVisual(popup.Child));
            source.Disposed += (_, _) => disposed = true;
        });
        Assert.True(disposed);
    }

    [Fact]
    public async Task ProcessExitRemovesHookBeforeClrThreadTeardown()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "EscapeHookProbe.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            try
            {
                var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(process.ExitCode == 0, await output + await errors);
                Assert.Contains("hook-ready", await output);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
    }

    [Fact]
    public void DispatcherShutdownRemovesHookEvenWithoutWindowClosed()
    {
        EscapeKeyHook? hook = null;
        Exception? error = null;
        // Dispatcher only: no keyboard/IME input manager, so this isolated shutdown does not
        // create the WPF TSF COM state that requires the shared long-lived STA test host.
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            try { hook = new EscapeKeyHook(); hook.Start(); Assert.True(hook.IsRunning); }
            catch (Exception ex) { error = ex; }
            finally { dispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Dispatcher-only shutdown test" };
        thread.SetApartmentState(ApartmentState.STA);
        try
        {
            thread.Start(); Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
            Assert.Null(error);
            Assert.NotNull(hook); Assert.False(hook.IsRunning);
        }
        finally { hook?.Dispose(); }
    }

    [Fact]
    public void NativeHookInstallsOnDedicatedThreadAndUnhooksOnDispose()
    {
        // Desktop.UiTests targets Windows/WPF; this test never injects keys into the user's desktop.
        using var hook = new EscapeKeyHook();
        hook.Start(); Assert.True(hook.IsRunning);
        Assert.Throws<InvalidOperationException>(hook.Start);
        _ = hook.Read(); _ = hook.ReadCompleted();
        hook.Dispose(); hook.Dispose(); Assert.False(hook.IsRunning);
        Assert.Throws<ObjectDisposedException>(hook.Start);
        using var neverStarted = new EscapeKeyHook(); neverStarted.Dispose();
    }

    [Fact]
    public void NativeVirtualKeysMapOnlyEscapeDownUpAndSystemVariants()
    {
        var foreground = true;
        using var hook = new EscapeKeyHook(() => foreground, TimeProvider.System);
        hook.RecordKey(0x41, 0x100); Assert.Equal(0, hook.Read().Press);
        hook.RecordKey(0x1B, 0x999); Assert.Equal(0, hook.Read().Press);
        hook.RecordKey(0x1B, 0x100); hook.RecordKey(0x1B, 0x100);
        Assert.Equal(1, hook.Read().Press); Assert.Null(hook.Read().Released);
        hook.RecordKey(0x1B, 0x101); Assert.NotNull(hook.Read().Released);
        hook.RecordKey(0x1B, 0x104); foreground = false; hook.RecordKey(0x1B, 0x104);
        Assert.False(hook.Read().Eligible);
        hook.RecordKey(0x1B, 0x105); Assert.NotNull(hook.Read().Released);
        Assert.Equal(2, hook.ReadCompleted().Count);
    }
}
