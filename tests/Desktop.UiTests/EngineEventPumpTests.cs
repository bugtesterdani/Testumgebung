using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;
using Testumgebung.Desktop.Views;

namespace Testumgebung.Desktop.UiTests;

public sealed partial class DevelopmentWorkspaceTests
{
    private static void VerifyAbortDuringEngineFlood(Dispatcher dispatcher)
    {
        using var runtime = new FloodRuntime();
        StepDefinition Code(string id) => BlockCatalog.Default.Create(BlockCatalog.Code, id, parameters: new Dictionary<string, string>
            { ["Sprache"] = "C#", ["Quelltext"] = id });
        var definition = new TestDefinition("Lasttest", "1", new("init", "Init"),
            new GroupDefinition("loop", "Loop").Add(Code("flood")), new GroupDefinition("fin", "Finalization").Add(Code("exit")));
        var shell = new ShellViewModel(new WpfUiDispatcher(dispatcher), project: new TestProject(definition), codeRuntime: runtime);
        var station = shell.SelectedStation;
        var view = new OperatorView { DataContext = shell, Width = 1280, Height = 900 };
        var abort = new AbortButton { Command = station.AbortCommand, Content = "Werkerabbruch" };
        var panel = new StackPanel(); panel.Children.Add(abort); panel.Children.Add(view);
        var window = Sta.ShowHost(panel);
        var run = station.StartSimulationAsync();
        try
        {
            // Während der Vorbereitung bleibt der STA-Thread bewusst stehen: 100.000 Ereignisse
            // müssen vor dem Input anstehen, ohne 100.000 Normal-Aufträge zu erzeugen.
            Assert.True(runtime.FullSecond.Task.Wait(TimeSpan.FromSeconds(10)), station.Error);
            Assert.True(runtime.Count >= 100000);
            var elapsed = Stopwatch.StartNew();
            TimeSpan? accepted = null;
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                abort.InvokeClick();
                accepted = elapsed.Elapsed;
            }));
            PumpFloodUntil(dispatcher, () => accepted is not null && runtime.AbortSignalReceived,
                state: () => $"Klick: {accepted}; Button aktiv: {abort.IsEnabled}; CanAbort: {station.CanAbort}; Signal: {runtime.AbortSignalReceived}; Lauf: {station.RunTask?.Status}",
                pollPriority: DispatcherPriority.Input);
            Assert.True(accepted < TimeSpan.FromSeconds(1), $"Abbruch erst nach {accepted}");
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1), $"Engine-Signal erst nach {elapsed.Elapsed}");
            Assert.True(station.IsAborting);
            Assert.Equal(StationStatusKind.Aborting, station.StatusKind);
            view.Measure(new Size(1280, 900)); view.Arrange(new Rect(0, 0, 1280, 900)); view.UpdateLayout();
            var banner = Descendants(view).OfType<Border>().Single(border =>
                BindingOperations.GetBindingExpression(border, UIElement.VisibilityProperty)?.ParentBinding.Path.Path == "IsAborting");
            Assert.Equal(Visibility.Visible, banner.Visibility);
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1), $"Abbruchbanner erst nach {elapsed.Elapsed}");
            Console.WriteLine($"Engine-Lasttest: {runtime.Count} Ereignisse; Klick {accepted.GetValueOrDefault().TotalMilliseconds:0.0} ms; Signal und sichtbares Banner {elapsed.Elapsed.TotalMilliseconds:0.0} ms.");
            runtime.ReleaseExit.TrySetResult();
            // Die 1-s-Abbruchgrenze ist oben bereits geprüft. Die vollständige Anzeige des
            // Rückstaus darf unter instrumentierten CI-Renderern länger dauern.
            PumpFloodUntil(dispatcher, () => run.IsCompleted && station.LastStatus is not null, TimeSpan.FromSeconds(60),
                () => $"Ereignisse: {runtime.Count}; Ablauf: {run.Status}; Engine: {station.RunTask?.Status}; Anzeige: {station.State}; Ergebnis: {station.LastStatus}");
            run.GetAwaiter().GetResult();
            Assert.True(station.LastStatus!.Value.OperatorAbort);
        }
        finally
        {
            runtime.Stop.Cancel(); runtime.ReleaseExit.TrySetResult();
            window.Close();
        }
    }

    private sealed class AbortButton : Button
    {
        public void InvokeClick() => OnClick();
    }

    private static void PumpFloodUntil(Dispatcher dispatcher, Func<bool> done, TimeSpan? timeout = null, Func<string>? state = null,
        DispatcherPriority pollPriority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(pollPriority, dispatcher) { Interval = TimeSpan.FromMilliseconds(5) };
        var deadline = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = timeout ?? TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { if (done()) frame.Continue = false; };
        deadline.Tick += (_, _) => frame.Continue = false;
        timer.Start(); deadline.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); deadline.Stop(); }
        Assert.True(done(), "Dispatcher-Lasttest hat das Zeitlimit überschritten. " + state?.Invoke());
    }

    private sealed class FloodRuntime : ICodeRuntime, IDisposable
    {
        public CancellationTokenSource Stop { get; } = new();
        public TaskCompletionSource FullSecond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationToken _runToken;
        // FullSecond publishes the token before the STA begins measuring. CancelAsync sets the
        // token immediately; an asynchronously scheduled registration is not the signal itself.
        public bool AbortSignalReceived => _runToken.IsCancellationRequested;
        public TaskCompletionSource ReleaseExit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count;
        public Task<string> GetRuntimeInfoAsync(CodeLanguage language, CancellationToken cancellationToken) => Task.FromResult("flood fixture");
        public Task<CompileResult> CompileAsync(CodeRequest request, CancellationToken cancellationToken) => Task.FromResult(new CompileResult(true, [], "fixture"));
        public async Task<CodeResult> InvokeAsync(CodeRequest request, IReadOnlyDictionary<string, object?> values, ICodeHost host, TimeSpan abortTimeout, CancellationToken cancellationToken)
        {
            if (request.Source == "exit")
            {
                await ReleaseExit.Task.WaitAsync(Stop.Token);
                return new(ResultRating.NResult, values);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Stop.Token);
            _runToken = cancellationToken;
            var watch = Stopwatch.StartNew();
            while (true)
            {
                linked.Token.ThrowIfCancellationRequested();
                // Die Ereignislast soll gemessen werden, ohne zusätzliche fortlaufende
                // IsIndeterminate-Animation auf dem bildschirmlosen CI-Renderer.
                for (var i = 0; i < 1000; i++) host.ReportLiveOutput(new("x", Percent: 50));
                var count = Interlocked.Add(ref Count, 1000);
                var wait = TimeSpan.FromSeconds(count / 100000d) - watch.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, linked.Token);
                if (count >= 100000) FullSecond.TrySetResult();
            }
        }
        public void Dispose() => Stop.Dispose();
    }
}

public sealed class WpfUiDispatcherTests
{
    [Fact]
    public void Background_work_and_delayed_followups_yield_to_input()
    {
        Sta.Run(dispatcher =>
        {
            var ui = new WpfUiDispatcher(dispatcher);
            var order = new List<string>();
            ui.PostBackground(() => order.Add("background"));
            ui.Post(() => order.Add("normal"));
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => order.Add("input")));
            Sta.Flush(dispatcher);
            Assert.Equal(new[] { "normal", "input", "background" }, order);
            var frame = new DispatcherFrame();
            ui.PostBackground(() => { order.Add("delayed"); frame.Continue = false; }, TimeSpan.FromMilliseconds(20));
            dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => order.Add("input2")));
            Dispatcher.PushFrame(frame);
            Assert.Equal(new[] { "input2", "delayed" }, order.TakeLast(2));
        });
    }
}
