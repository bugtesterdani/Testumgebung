using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Domain.Code;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Presentation.Mvvm;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class EngineEventPumpTests
{
    [Fact]
    public void DiagnosticBacklogIncludesQueuedAndPendingEventsAndClearsOnDispose()
    {
        var dispatcher = new Dispatcher();
        var clock = new Clock();
        using var pump = new Testumgebung.Presentation.EngineEventPump(dispatcher, _ => clock.Ticks += TimeSpan.TicksPerSecond, clock);
        pump.Enqueue(Log("first")); pump.Enqueue(Log("second"));
        Assert.Equal(2, pump.Backlog);
        dispatcher.One();
        Assert.Equal(1, pump.Backlog);
        dispatcher.All();
        Assert.Equal(0, pump.Backlog);
        pump.Enqueue(Log());
        pump.Dispose();
        Assert.Equal(0, pump.Backlog);
    }
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static LiveOutputReported Live(string text, string node = "n", string channel = "out", bool reset = false, double? percent = null, string? status = null)
        => new(new(text, percent, status, channel, reset)) { Time = Now, RunId = "run", NodeId = node, Path = node };
    private static Diagnostic Log(string text = "gleich", string node = "n") => new(node, text) { Time = Now, RunId = "run" };
    private static StateChanged State(EngineState state) => new(state) { Time = Now, RunId = "run" };
    private sealed class Clock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }
    private sealed class Dispatcher : IUiDispatcher
    {
        public ConcurrentQueue<Action> Work { get; } = new();
        public List<TimeSpan> Delays { get; } = [];
        public void Post(Action action) => throw new InvalidOperationException("Engine events must use Background");
        public void PostBackground(Action action) { Delays.Add(TimeSpan.Zero); Work.Enqueue(action); }
        public void PostBackground(Action action, TimeSpan delay) { Delays.Add(delay); Work.Enqueue(action); }
        public void One() { Assert.True(Work.TryDequeue(out var action)); action(); }
        public void All() { while (Work.TryDequeue(out var action)) action(); }
    }

    private sealed class PriorityDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _normal = new(), _background = new();
        public void Post(Action action) => _normal.Enqueue(action);
        public void PostBackground(Action action) => _background.Enqueue(action);
        public void Pump()
        {
            while (_normal.TryDequeue(out var action) || _background.TryDequeue(out action)) action();
        }
        public async Task Until(Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            do
            {
                Pump();
                if (done()) return;
                if (DateTime.UtcNow > deadline) throw new TimeoutException("Priority dispatcher did not reach expected state");
                await Task.Delay(1);
            } while (true);
        }
    }

    private sealed class BreakpointRuntime : ICodeRuntime
    {
        public Task<string> GetRuntimeInfoAsync(CodeLanguage language, CancellationToken cancellationToken) => Task.FromResult("fixture");
        public Task<CompileResult> CompileAsync(CodeRequest request, CancellationToken cancellationToken) => Task.FromResult(new CompileResult(true, [], "fixture"));
        public async Task<CodeResult> InvokeAsync(CodeRequest request, IReadOnlyDictionary<string, object?> values, ICodeHost host, TimeSpan abortTimeout, CancellationToken cancellationToken)
        {
            await host.DebugAsync(new(1, "line", new Dictionary<string, object?>()));
            return new(ResultRating.Pass, values);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Code_pause_display_follows_pending_step_events_in_normal_and_targeted_runs(bool targeted)
    {
        var code = BlockCatalog.Default.Create(BlockCatalog.Code, "code", "Code", new Dictionary<string, string>
            { ["Sprache"] = "C#", ["Quelltext"] = "return Pass();" });
        var definition = Kit.Test(Kit.Group("loop").Add(code));
        var ui = new PriorityDispatcher(); var runtime = new BreakpointRuntime();
        var station = new StationViewModel("Station", () => new TestProject(definition), new ResourceManager(), ui, codeRuntime: runtime);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var markers = new List<RunMarker>();
        station.Debug.MarkNode = (id, marker) => { if (id == "code") markers.Add(marker); };
        station.Debug.Controller.SetCodeBreakpoint("code", 1);
        station.Debug.Controller.CodeLinePaused += _ => reached.TrySetResult();
        var run = targeted
            ? station.Debug.ExecuteTargetedAsync("code", () => new TestRun(definition, new TestRunOptions { Debugger = station.Debug.Controller, CodeRuntime = runtime }))
            : station.StartSimulationAsync();
        try
        {
            // Both the earlier StepStarted and the code pause must be queued before display.
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ui.Pump();
            Assert.True(station.Debug.IsCodePaused);
            Assert.True(station.Debug.Controller.IsCodePaused);
            Assert.Equal(new[] { RunMarker.Running, RunMarker.Paused }, markers);
            station.Debug.CodeContinueCommand.Execute(null);
            await ui.Until(() => run.IsCompleted);
            ui.Pump();
            Assert.False(station.Debug.IsCodePaused);
            Assert.Equal(RunMarker.Done, markers.Last());
        }
        finally
        {
            if (station.Debug.Controller.IsCodePaused) station.Debug.Controller.CodeStop();
            await run.WaitAsync(TimeSpan.FromSeconds(10)); ui.Pump();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Waiting_prompt_and_answer_registration_use_one_card_with_background_priority(bool abort)
    {
        var ask = BlockCatalog.Default.Create(BlockCatalog.Operator, "ask", "Ask", new Dictionary<string, string>());
        var project = new TestProject(Kit.Test(Kit.Group("loop").Add(ask)));
        var ui = new PriorityDispatcher();
        var station = new StationViewModel("Station", () => project, new ResourceManager(), ui);
        var run = station.StartSimulationAsync();
        await ui.Until(() => station.Contents.Any(card => card.IsAwaiting));
        var card = Assert.Single(station.Contents);
        Assert.True(card.IsAwaiting);
        if (abort) station.RequestAbort();
        else card.Confirm();
        await ui.Until(() => run.IsCompleted && station.LastStatus is not null);
        await run;
        Assert.Empty(station.Contents);
        Assert.Equal(abort, station.LastStatus!.Value.OperatorAbort);
        Assert.True(station.CanStart);
    }

    [Fact]
    public void Live_output_merges_by_card_and_retains_last_nonnull_status_and_percent()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        pump.Enqueue(Live(new string('a', 25000), percent: 5, status: "first"));
        pump.Enqueue(Live("other", "other"));
        pump.Enqueue(Live("channel", channel: "second"));
        pump.Enqueue(Live("end", status: "last"));
        Assert.Single(ui.Work); Assert.Empty(output); ui.All();
        Assert.Equal(3, output.Count);
        var merged = Assert.IsType<LiveOutputReported>(output.Last());
        Assert.Equal(new string('a', 19997) + "end", merged.Update.Text);
        Assert.Equal(5, merged.Update.Percent); Assert.Equal("last", merged.Update.Status);
    }

    [Fact]
    public void Reset_discards_pending_text_status_and_percent_but_survives_later_appends()
    {
        var ui = new Dispatcher(); var cards = new LiveOutputCollection();
        cards.Apply("n", "n", new("old card", 90, "old", "out"));
        var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, item => { output.Add(item); var live = (LiveOutputReported)item; cards.Apply(live.NodeId, live.Path, live.Update); }, new Clock());
        pump.Enqueue(Live("discard", percent: 50, status: "discard"));
        pump.Enqueue(Live("new", reset: true)); pump.Enqueue(Live(" tail", percent: 20)); ui.All();
        Assert.Single(output);
        var card = Assert.Single(cards.Items);
        Assert.Equal("new tail", card.Text); Assert.Equal("", card.Status); Assert.Equal(20, card.Percent);
        Assert.True(((LiveOutputReported)output[0]).Update.Reset);
    }

    [Fact]
    public void Latest_state_and_trace_are_coalesced_but_never_across_semantic_boundaries()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        var first = State(EngineState.Initializing); var last = State(EngineState.Executing);
        var trace1 = new TraceUpdated(new([])) { Time = Now, RunId = "run" };
        var trace2 = trace1 with { Data = new([]) };
        pump.Enqueue(first); pump.Enqueue(trace1); pump.Enqueue(last); pump.Enqueue(trace2);
        var boundary = Log(); pump.Enqueue(boundary); pump.Enqueue(first); ui.All();
        Assert.Equal(new EngineEvent[] { last, trace2, boundary, first }, output);
    }

    [Fact]
    public void Critical_events_and_step_results_are_delivered_exactly_once_in_order()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        EngineEvent[] events =
        [
            new OperatorContentShown(new(OperatorPromptKind.Instruction, "prompt")) { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new OperatorAnswered("display", true) { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new OperatorContentCleared("scope") { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new DutRunStarted("dut") { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new DutRunCompleted("dut", "id", new(ResultRating.Pass, false), Now, "1") { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new OperatorAbortRequested(1, "abort") { Time = Now, RunId = "run" },
            new Paused(new("n", "n", "n", 1, false, ResultRating.Pass, ResultRating.NResult, 1, null)) { Time = Now, RunId = "run" },
            new Resumed(DebugCommand.Continue) { Time = Now, RunId = "run" },
            new GroupEntered("scope", false) { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new GroupCompleted(ResultRating.Fail, 1, false) { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
            new VersionActivated("1", "2") { Time = Now, RunId = "run" },
            new StepCompleted(ResultRating.Fail, 12, "V", 1, 10, "fail", false) { Time = Now, RunId = "run", NodeId = "n", Path = "n" },
        ];
        foreach (var item in events.Concat(events)) { pump.Enqueue(Live("before")); pump.Enqueue(item); pump.Enqueue(Live("after")); }
        ui.All(); Assert.Equal(events.Concat(events), output.Where(item => item is not LiveOutputReported));
        Assert.Equal(events.Length * 2 + 1, output.OfType<LiveOutputReported>().Count());
    }

    [Theory]
    [InlineData(1000, false)]
    [InlineData(1234, true)]
    public void Consecutive_identical_diagnostics_get_a_counter_only_with_backlog(int count, bool summarized)
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        for (var i = 0; i < count; i++) pump.Enqueue(Log());
        ui.All(); Assert.Equal(summarized ? 1 : count, output.Count);
        Assert.Equal(summarized ? "gleich (1.234×)" : "gleich", ((Diagnostic)output[0]).Message);
    }

    [Fact]
    public void Diagnostic_counter_stops_at_changed_nodes_messages_and_intervening_events()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        for (var i = 0; i < 1100; i++) pump.Enqueue(Log());
        pump.Enqueue(Log(node: "other")); pump.Enqueue(Log("changed")); pump.Enqueue(Live("boundary")); pump.Enqueue(Log());
        ui.All();
        Assert.Equal(new[] { "gleich (1.100×)", "gleich", "changed", "gleich" }, output.OfType<Diagnostic>().Select(x => x.Message));
        Assert.IsType<LiveOutputReported>(output[3]);
    }

    [Fact]
    public void Batches_are_bounded_completion_is_ordered_and_empty_to_nonempty_posts_immediately()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        for (var i = 0; i < 4001; i++) pump.Enqueue(Log(i.ToString()));
        var completed = false; pump.Post(() => completed = true);
        Assert.False(pump.IsIdle);
        Assert.Single(ui.Work); ui.One(); Assert.Equal(2000, output.Count); Assert.False(completed); Assert.Single(ui.Work);
        Assert.Equal(TimeSpan.FromMilliseconds(100), ui.Delays.Last()); ui.All();
        Assert.True(completed); Assert.Equal(4001, output.Count); Assert.True(pump.IsIdle);
        pump.Enqueue(Log()); Assert.Equal(TimeSpan.Zero, ui.Delays.Last()); ui.All();
    }

    [Fact]
    public void Time_budget_yields_without_losing_the_rest_of_a_batch()
    {
        var ui = new Dispatcher(); var clock = new Clock(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, item => { output.Add(item); clock.Ticks += TimeSpan.FromMilliseconds(16).Ticks; }, clock);
        pump.Enqueue(Log("first")); pump.Enqueue(Log("second")); ui.One(); Assert.Single(output); Assert.Single(ui.Work);
        ui.All(); Assert.Equal(2, output.Count);
    }

    [Fact]
    public void Disposal_blocks_stale_events_and_completion_callbacks()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        var pump = new EngineEventPump(ui, output.Add, new Clock());
        pump.Enqueue(Log()); pump.Post(() => throw new InvalidOperationException()); pump.Dispose(); pump.Enqueue(Log()); ui.All(); Assert.Empty(output);
    }

    [Fact]
    public void Concurrent_producers_schedule_one_background_job_and_preserve_every_distinct_log()
    {
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        Parallel.For(0, 10000, i => pump.Enqueue(Log(i.ToString())));
        Assert.Single(ui.Work); ui.All(); Assert.Equal(10000, output.Count); Assert.Equal(10000, output.OfType<Diagnostic>().Select(x => x.Message).Distinct().Count());
    }

    [Fact]
    public void Immediate_dispatcher_handles_reentrant_events_without_recursive_stack_growth()
    {
        var count = 0; EngineEventPump? pump = null;
        pump = new EngineEventPump(ImmediateDispatcher.Instance, _ => { if (++count < 10000) pump!.Enqueue(Log()); });
        using (pump) pump.Enqueue(Log());
        Assert.Equal(10000, count);
    }

    [Fact]
    public async Task Recorder_receives_all_original_events_before_UI_drain_and_is_not_mutated_by_summary()
    {
        var dut = Kit.Group("dut").Var("Kennung", VarType.String, "SN-1").Add(Steps.Code("work", "work", ctx =>
        {
            for (var i = 0; i < 1200; i++) ctx.Log("diagnostic");
            return StepOutcome.Fail("failed", 12);
        }));
        dut.IsDutRun = true;
        var run = new TestRun(Kit.Test(Kit.Group("loop").Add(dut)));
        var recorder = new ResultRecorder(run);
        ResultRun? recorded = null; recorder.RunRecorded += result => recorded = result;
        var ui = new Dispatcher(); var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        run.EventRaised += pump.Enqueue;
        await run.RunAsync();
        Assert.NotNull(recorded); Assert.Empty(output);
        Assert.Equal(1200, recorded.Events.Count(item => item.Kind == ResultEventKind.Diagnostic));
        var original = System.Text.Json.JsonSerializer.Serialize(recorded);
        ui.All();
        Assert.Equal("diagnostic (1.200×)", Assert.Single(output.OfType<Diagnostic>()).Message);
        Assert.Equal(original, System.Text.Json.JsonSerializer.Serialize(recorded));
        Assert.Contains(recorded.Events, item => item.Rating == ResultRating.Fail && item.Message == "failed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Station_summarizes_identical_protocol_rows_without_merging_different_nodes(bool differentNodes)
    {
        StepDefinition Wait(string id) => BlockCatalog.Default.Create(BlockCatalog.Wait, id, "Warten", new Dictionary<string, string> { ["Dauer"] = "0" });
        var loop = Kit.Group("loop").Add(Wait("first"));
        if (differentNodes) loop.Add(Wait("second"));
        loop.Repetition = new(RepeatMode.Count, Count: differentNodes ? 600 : 1200);
        var project = new TestProject(Kit.Test(loop)); var ui = new QueueDispatcher();
        var station = new StationViewModel("Station", () => project, new ResourceManager(), ui, clock: new VirtualClock());
        await station.StartSimulationAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(station.CanStart);
        await station.StartSimulationAsync(); // Kein neuer Lauf darf die ausstehenden Abschlussereignisse verdrängen.
        ui.Pump();
        Assert.True(station.CanStart);
        var rows = station.Protocol.Where(row => row.Kind == ProtocolKind.Step).ToArray();
        Assert.Equal(1200, rows.Sum(row => row.Occurrences));
        Assert.Contains(station.Protocol, row => row.Kind == ProtocolKind.Info && row.NodeId == "loop" && row.Status == "Gruppe abgeschlossen");
        if (differentNodes) Assert.All(rows, row => Assert.Equal(1, row.Occurrences));
        else Assert.Contains(rows, row => row.Occurrences > 1 && row.StatusText.Contains('×'));
        Assert.Equal(EngineState.Completed, station.State);
    }

    [Fact]
    public async Task Paired_start_command_is_notified_when_pending_station_display_finishes()
    {
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var ui = new QueueDispatcher();
        var shell = new ShellViewModel(ui, project: project, stations: new StationCoordinator(StationSetup.Default(project, 2), new ResourceManager()));
        var pair = shell.PairedStations; pair.Enabled = true; pair.Order = "order";
        var readyNotified = false;
        pair.StartCommand.CanExecuteChanged += (_, _) =>
        { if (pair.CanStart && pair.First!.LastStatus is not null) readyNotified = true; };
        await pair.First!.StartSimulationAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(pair.CanStart); Assert.False(readyNotified);
        ui.Pump();
        Assert.True(pair.CanStart); Assert.True(readyNotified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Consecutive_targeted_runs_preserve_earlier_debug_events_until_UI_catches_up(bool previousNormalRun)
    {
        StepDefinition Evaluate(string id) => BlockCatalog.Default.Create(BlockCatalog.Evaluate, id, id,
            new Dictionary<string, string> { ["Bedingung"] = "true" });
        var definition = Kit.Test(Kit.Group("loop").Add(Evaluate("first"), Evaluate("second")));
        var ui = new QueueDispatcher();
        var station = new StationViewModel("Station", () => new TestProject(definition), new ResourceManager(), ui);
        if (previousNormalRun) { await station.StartSimulationAsync(); ui.Pump(); }
        var previousRun = station.Run;
        var readyNotified = false;
        station.StartCommand.CanExecuteChanged += (_, _) => { if (station.CanStart) readyNotified = true; };
        var completed = new List<string>();
        station.Debug.MarkNode = (id, marker) => { if (marker == RunMarker.Done) completed.Add(id); };
        await station.Debug.ExecuteTargetedAsync("first", () => new TestRun(definition));
        await station.Debug.ExecuteTargetedAsync("second", () => new TestRun(definition));
        Assert.Empty(completed);
        Assert.True(station.Debug.CanExecuteTargeted);
        Assert.False(station.CanStart); Assert.False(readyNotified);
        await station.StartSimulationAsync(); Assert.Same(previousRun, station.Run);
        ui.Pump();
        Assert.True(station.CanStart); Assert.True(readyNotified);
        Assert.Contains("first", completed); Assert.Contains("second", completed);
        Assert.StartsWith("Ausgeführt: PASS", station.Debug.TargetResult);
        await station.StartSimulationAsync(); ui.Pump();
        Assert.NotSame(previousRun, station.Run);
        Assert.Equal(ResultRating.Pass, station.LastStatus!.Value.Rating);
    }

    [Fact]
    public async Task Active_targeted_execution_blocks_normal_start_even_when_its_display_is_idle()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new StepDefinition("gate", "Gate", new DelegateAction(async _ =>
        {
            reached.TrySetResult();
            await release.Task;
            return StepOutcome.Pass();
        }));
        var definition = Kit.Test(Kit.Group("loop").Add(step));
        var ui = new QueueDispatcher();
        var station = new StationViewModel("Station", () => new TestProject(definition), new ResourceManager(), ui);
        var targeted = station.Debug.ExecuteTargetedAsync("gate", () => new TestRun(definition));
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10)); ui.Pump();
            Assert.False(station.CanStart); Assert.True(station.Debug.CanExecuteTargeted);
            await station.StartSimulationAsync(); Assert.Null(station.Run);
        }
        finally { release.TrySetResult(); }
        await targeted.WaitAsync(TimeSpan.FromSeconds(10)); ui.Pump();
        Assert.True(station.CanStart);
    }

    [Fact]
    public void Html_view_updates_merge_or_replace_without_crossing_lifecycle_barriers()
    {
        var ui = new Dispatcher();
        var output = new List<EngineEvent>();
        using var pump = new EngineEventPump(ui, output.Add, new Clock());
        pump.Enqueue(new OperatorViewOpened("Program", "p", OperatorViewLifetime.Run, true, "{}") { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewUpdated("p", "{\"a\":1}", true) { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewUpdated("p", "{\"b\":2}", true) { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewOpened("Step", "s", OperatorViewLifetime.Group, true, "{}") { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewUpdated("s", "{\"old\":1}", true) { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewUpdated("s", "{\"new\":2}", false) { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewUpdated("s", "{\"extra\":3}", true) { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewClosed("s") { Time = Now, RunId = "run" });
        pump.Enqueue(new OperatorViewClosed("p") { Time = Now, RunId = "run" });
        ui.All();
        Assert.Collection(output,
            item => Assert.IsType<OperatorViewOpened>(item),
            item => { var update = Assert.IsType<OperatorViewUpdated>(item); Assert.True(update.Merge); Assert.Equal("{\"a\":1,\"b\":2}", update.Json); },
            item => Assert.IsType<OperatorViewOpened>(item),
            item => { var update = Assert.IsType<OperatorViewUpdated>(item); Assert.False(update.Merge); Assert.Equal("{\"new\":2,\"extra\":3}", update.Json); },
            item => Assert.Equal("s", Assert.IsType<OperatorViewClosed>(item).DisplayId),
            item => Assert.Equal("p", Assert.IsType<OperatorViewClosed>(item).DisplayId));
    }
}
