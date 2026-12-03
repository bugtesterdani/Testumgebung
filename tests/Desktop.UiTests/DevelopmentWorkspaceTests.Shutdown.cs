using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Identity;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation.Settings;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyBoundedWindowShutdown(Dispatcher dispatcher)
    {
        foreach (var mode in new[] { "timeout", "force", "force-enter", "force-space", "fault", "session", "display-error" })
        {
            var folder = Path.Combine(Path.GetTempPath(), "tu-bounded-close-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            using var runtime = new NonCooperativeRuntime();
            var settingsStore = new SettingsStore(Path.Combine(folder, "settings.json"), new DpapiSecretProtector());
            settingsStore.Save(new AppSettings { ResultFolder = Path.Combine(folder, "results"), Database = new() { Provider = DatabaseChoice.None } });
            var exited = false;
            var logged = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            var window = new MainWindow(new MainWindowStartup
            {
                SettingsStore = settingsStore, StationStore = new(Path.Combine(folder, "stations.json")),
                AccessStore = new AccessConfigStore(Path.Combine(folder, "access.json")), Arguments = ["--development"],
                ShowMessage = (text, _, _) => text.StartsWith("Ungespeicherte", StringComparison.Ordinal) ? MessageBoxResult.No : MessageBoxResult.Yes,
                AbortBudget = TimeSpan.FromMilliseconds(mode.StartsWith("force", StringComparison.Ordinal) ? 30000 : 60), CodeRuntime = runtime,
                ExitProcess = _ => exited = true, LogFault = logged.Enqueue,
                CreateResultServices = settings => new ResultServices(settings, new NoDatabase(), Path.Combine(folder, "outbox"), Path.Combine(folder, "db"),
                    recoveryFolder: Path.Combine(folder, "recovery"), releaseFolder: Path.Combine(folder, "releases"), journalFolder: Path.Combine(folder, "journal"))
            }) { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000 };
            var closed = false;
            window.Closed += (_, _) => closed = true;
            Task? running = null;
            try
            {
                window.Show();
                Wait(() => window.StartupSafetyTask.IsCompleted, dispatcher);
                var loop = new GroupDefinition("loop", "Loop");
                loop.Add(BlockCatalog.Default.Create(BlockCatalog.Code, "hang", parameters: new Dictionary<string, string> { ["Sprache"] = "C#", ["Quelltext"] = "hang" }));
                window.Shell.Editor.Load(new TestProject(new TestDefinition("Hang", "1", new("init", "Init"), loop, new("fin", "Finalization"))));
                var pool = window.Shell.Coordinator.Pool;
                var device = window.Shell.Coordinator.Setup.Devices[0];
                var key = DevicePool.InstanceKey(device, window.Shell.SelectedStation.Name);
                var safe = new ShutdownProbe();
                ((Dictionary<string, IHardwareAdapter>)typeof(DevicePool).GetField("_devices", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pool)!).Add(key, safe);
                running = window.Shell.SelectedStation.StartSimulationAsync();
                Wait(() => runtime.Entered.Task.IsCompleted, dispatcher);
                Assert.False(running.IsCompleted);
                if (mode == "display-error")
                {
                    var thrown = 0;
                    window.Shell.SelectedStation.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName == "CanStart" && Interlocked.Exchange(ref thrown, 1) == 0)
                            throw new IOException("Fehler in der Abschlussanzeige");
                    };
                }
                var elapsed = Stopwatch.StartNew();
                if (mode == "session") window.EndSession();
                // Fault-close bypasses prompts; all paths use the same bounded close orchestration.
                if (mode == "fault" || mode == "session") window.CloseAfterFault();
                else window.Close();
                if (mode.StartsWith("force", StringComparison.Ordinal))
                {
                    var button = (Button)window.FindName("LifecycleForceButton");
                    Assert.True(button.IsEnabled);
                    if (mode == "force") button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else VerifyShutdownKeyboard(button, mode == "force-enter" ? Key.Enter : Key.Space);
                }
                Wait(() => closed, dispatcher);
                Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(8));
                Assert.True(exited);
                Assert.True(safe.Attempts > 0);
                Assert.True(runtime.Aborted.Task.IsCompleted);
                Assert.NotEmpty(logged);
            }
            finally
            {
                runtime.Release.TrySetResult();
                if (running is not null) Wait(() => running.IsCompleted, dispatcher);
                if (!closed) { window.CloseAfterFault(); Wait(() => closed, dispatcher); }
                Wait(() => TryDeleteWindowDirectory(folder), dispatcher);
                Sta.Flush(dispatcher);
                Assert.False(dispatcher.HasShutdownStarted);
            }
        }
    }

    private static void VerifyShutdownKeyboard(Button button, Key activation)
    {
        var source = PresentationSource.FromVisual(button)!;
        KeyEventArgs Preview(Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            button.RaiseEvent(args);
            return args;
        }
        Assert.True(Preview(Key.F1).Handled);
        Assert.False(Preview(Key.Tab).Handled);
        Assert.False(Preview(activation).Handled);
        button.Focus();
        Assert.True(button.IsKeyboardFocused);
        button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, activation) { RoutedEvent = Keyboard.KeyDownEvent });
        button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, activation) { RoutedEvent = Keyboard.KeyUpEvent });
    }

    private sealed class NonCooperativeRuntime : ICodeRuntime, IDisposable
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Aborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string> GetRuntimeInfoAsync(CodeLanguage language, CancellationToken cancellationToken) => Task.FromResult("fixture");
        public Task<CompileResult> CompileAsync(CodeRequest request, CancellationToken cancellationToken) => Task.FromResult(new CompileResult(true, [], "fixture"));
        public async Task<CodeResult> InvokeAsync(CodeRequest request, IReadOnlyDictionary<string, object?> values, ICodeHost host, TimeSpan abortTimeout, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            using var registration = cancellationToken.Register(() => Aborted.TrySetResult());
            await Release.Task; // Absichtlich ohne Token; erst der Test gibt den Aufruf wieder frei.
            return new(ResultRating.NResult, values);
        }
        public void Dispose() => Release.TrySetResult();
    }

    private sealed class ShutdownProbe : IHardwareAdapter, ISafeStateAdapter
    {
        public int Attempts;
        public string Name => "Abschaltprobe";
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SafeStateAsync(CancellationToken cancellationToken) { Interlocked.Increment(ref Attempts); return Task.CompletedTask; }
    }
}
