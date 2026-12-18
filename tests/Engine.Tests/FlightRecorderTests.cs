using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class FlightRecorderTests
{
#if DB_PROVIDERS
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public FlightRecorderTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    private void BenchmarkOutput(string message) => _output.WriteLine(message);
#else
    private static void BenchmarkOutput(string message) => Console.WriteLine(message);
#endif
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Ring_retains_latest_in_order_and_releases_on_close()
    {
        var buffer = new FlightRecorderBuffer(3);
        Assert.Empty(buffer.Snapshot());
        buffer.Add("a"); buffer.Add("b");
        Assert.Equal(new object[] { "a", "b" }, buffer.Snapshot());
        buffer.Add("c"); buffer.Add("d"); buffer.Add("e");
        Assert.Equal(new object[] { "c", "d", "e" }, buffer.Snapshot());
        buffer.Close();
        buffer.Add("ignored");
        Assert.Empty(buffer.Snapshot());
        Assert.Throws<ArgumentOutOfRangeException>(() => new FlightRecorderBuffer(0));
    }

    [Fact]
    public void Ring_preserves_last_evicted_version_for_snapshot_origin()
    {
        var buffer = new FlightRecorderBuffer(2);
        var activation = new VersionActivated("1", "2") { Time = DateTimeOffset.UnixEpoch, RunId = "r" };
        buffer.Add(activation);
        buffer.Add("a");
        Assert.Equal(2, buffer.Snapshot(out var version).Length);
        Assert.Null(version);
        buffer.Add("b");
        Assert.Equal(new object[] { "a", "b" }, buffer.Snapshot(out version));
        Assert.Equal("2", version);
        buffer.Close();
        Assert.Empty(buffer.Snapshot(out version));
        Assert.Null(version);
    }

    [Fact]
    public void Rate_limit_counts_suppressed_captures_in_rolling_hour()
    {
        var time = new ManualTime();
        var rate = new FlightRecorderRateLimit(time);
        for (var i = 0; i < 20; i++) Assert.True(rate.TryReserve(out _));
        Assert.False(rate.TryReserve(out _));
        time.Now += TimeSpan.FromMinutes(59);
        Assert.False(rate.TryReserve(out _));
        time.Now += TimeSpan.FromMinutes(1);
        Assert.True(rate.TryReserve(out var suppressed));
        Assert.Equal(2, suppressed);
        Assert.True(rate.TryReserve(out suppressed));
        Assert.Equal(0, suppressed);
    }

    [Fact]
    public async Task Suppressed_count_is_written_to_next_snapshot_and_failed_writer_is_isolated()
    {
        var time = new ManualTime();
        var rate = new FlightRecorderRateLimit(time);
        for (var i = 0; i < 20; i++) Assert.True(rate.TryReserve(out _));
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? headerJson = null;
        var flight = new FlightRecorder(3, rate, new StationSetup(), "diagnose", "run", new { },
            log: error => failure.TrySetResult(error), write: (_, header, _) =>
            {
                headerJson = JsonSerializer.Serialize(header);
                throw new IOException("Datenträger voll");
            });
        Assert.Null(flight.Capture("unterdrückt", new { }));
        time.Now += TimeSpan.FromHours(1);
        Assert.NotNull(flight.Capture("neuer Vorfall", new { }));
        Assert.IsType<IOException>(await failure.Task.Within());
        Assert.Contains("\"UnterdrueckteDateien\":1", headerJson);
        flight.Close();
        Assert.Null(flight.Capture("beendet", new { }));
    }

    [Fact]
    public async Task Export_keeps_only_recent_entries_and_masks_secrets_with_A1_writer()
    {
        var dir = Directory.CreateTempSubdirectory("flight-mask-");
        try
        {
            var flight = new FlightRecorder(3, new(), new StationSetup(), dir.FullName, "run", new { });
            flight.Record(new(DateTimeOffset.Now, "note", null, null, 0, "oldest"));
            flight.Record(new(DateTimeOffset.Now, "note", null, null, 0, "recent"));
            flight.Record(new(DateTimeOffset.Now, "variable", null, null, 0,
                new VariableTraceValue("root", "Password", "String", "secret-old", "secret-new", null)));
            Assert.NotNull(flight.Capture("ERROR", new { }));
            flight.Close();
            var json = await WaitForFile(dir.FullName);
            Assert.DoesNotContain("oldest", json);
            Assert.Contains("recent", json);
            Assert.DoesNotContain("secret-old", json);
            Assert.DoesNotContain("secret-new", json);
            Assert.Contains("***", json);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static TestDefinition Dut(ResultRating rating)
    {
        var dut = Group("dut").Var("Kennung", VarType.String, "SN").Add(Steps.Rate("check", rating));
        dut.IsDutRun = true;
        return Test(Group("loop").Add(dut));
    }

    private static FlightRecorder MemoryFlight(ConcurrentQueue<(string Path, object Header, object[] Entries)> exports, string runId = "run")
        => new(100, new(), new StationSetup(), "diagnose", runId, new { Program = "Test" },
            write: (path, header, entries) => exports.Enqueue((path, header, entries)));

    private static TestRun ExecuteWith(TestDefinition definition, FlightRecorder flight, EmergencyRunRegistry? registry = null,
        LoopWatchdogOptions? watchdog = null)
        => new(definition, new TestRunOptions
        {
            Clock = new VirtualClock(), Trace = flight, FlightRecorder = flight,
            EmergencyRegistry = registry, LoopWatchdog = watchdog ?? new()
        }, runId: "run");

    [Theory]
    [InlineData(ResultRating.Pass)]
    [InlineData(ResultRating.Fail)]
    [InlineData(ResultRating.Error)]
    public async Task Only_error_dut_exports_not_pass_or_fail(ResultRating rating)
    {
        var dir = Directory.CreateTempSubdirectory("flight-dut-");
        try
        {
            var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flight = new FlightRecorder(100, new(), new StationSetup(), dir.FullName, "run", new { Program = "Test" },
                completed: () => completed.TrySetResult());
            var run = ExecuteWith(Dut(rating), flight);
            Assert.Equal(rating, (await run.RunAsync().Within()).Rating);
            if (rating != ResultRating.Error)
            {
                Assert.Empty(Directory.GetFiles(dir.FullName));
                Assert.False(completed.Task.IsCompleted);
                return;
            }
            await completed.Task.Within();
            var json = await WaitForFile(dir.FullName);
            Assert.Contains("Flugschreiber", json);
            Assert.Contains("DutRunStarted", json);
            Assert.Contains("DutRunCompleted", json);
            Assert.Contains("flight-trigger", json);
            var result = new ResultRun { RunId = "dut", StationRunId = "run" };
            var path = RunTraceFiles.FindLocalResultTrace(result, flightDirectory: dir.FullName);
            Assert.NotNull(path);
            Assert.True(RunTraceIndex.Build(path!).Count > 2);
            Assert.Null(RunTraceFiles.FindLocalResultTrace(new ResultRun { RunId = "different", StationRunId = "other" }, flightDirectory: dir.FullName));
        }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task<string> WaitForFile(string directory)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            foreach (var file in Directory.GetFiles(directory, "*.jsonl"))
            {
                try
                {
                    var text = File.ReadAllText(file);
                    if (text.Contains("\"k\":\"footer\"", StringComparison.Ordinal)) return text;
                }
                catch (IOException) { }
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("Flugschreiber-Datei nicht abgeschlossen.");
    }

    [Fact]
    public async Task Operator_abort_captures_previous_events()
    {
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var probe = new Probe();
        var run = ExecuteWith(Test(Group("loop").Add(probe.Gate("waiting"))), MemoryFlight(exports));
        var task = run.RunAsync();
        await probe.WhenReached("waiting");
        run.RequestAbort();
        await task.Within();
        Assert.True(SpinWait.SpinUntil(() => !exports.IsEmpty, Kit.Timeout));
        var capture = Assert.Single(exports);
        Assert.Contains(capture.Entries, x => x is StepStarted { NodeId: "waiting" });
        Assert.Contains(capture.Entries, x => x is OperatorAbortRequested);
    }

    private sealed class AbortPublicationClock : IClock, IDisposable
    {
        private readonly VirtualClock _clock = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _abortThread;

        public Task Blocked => _blocked.Task;
        public void BlockCurrentThread() => Volatile.Write(ref _abortThread, Environment.CurrentManagedThreadId);
        public void Release() => _release.Set();

        public DateTimeOffset Now
        {
            get
            {
                if (Environment.CurrentManagedThreadId == Volatile.Read(ref _abortThread))
                {
                    _blocked.TrySetResult();
                    if (!_release.Wait(Kit.Timeout)) throw new TimeoutException("Abbruchmeldung nicht freigegeben.");
                }
                return _clock.Now;
            }
        }

        public Task Delay(TimeSpan duration, CancellationToken token) => _clock.Delay(duration, token);
        public void Dispose() => _release.Dispose();
    }

    [Fact]
    public async Task Fast_abort_finishes_execution_before_event_publication_and_still_exports_history()
    {
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var probe = new Probe();
        using var clock = new AbortPublicationClock();
        var flight = MemoryFlight(exports);
        var run = new TestRun(Test(Group("loop").Add(probe.Gate("waiting"))),
            new TestRunOptions { Clock = clock, FlightRecorder = flight, Trace = flight });
        var executing = run.RunAsync();
        await probe.WhenReached("waiting");
        var aborting = Task.Run(() =>
        {
            clock.BlockCurrentThread();
            run.RequestAbort();
        });
        try
        {
            // RequestAbort has signalled cancellation and is blocked on the event timestamp.
            await clock.Blocked.Within();
            var status = await executing.Within();
            Assert.True(status.OperatorAbort);
            Assert.False(aborting.IsCompleted);
            Assert.Empty(exports);
        }
        finally
        {
            clock.Release();
            await aborting.Within();
        }
        Assert.True(SpinWait.SpinUntil(() => !exports.IsEmpty, Kit.Timeout));
        var capture = Assert.Single(exports);
        Assert.Contains(capture.Entries, x => x is StepStarted { NodeId: "waiting" });
        Assert.Contains(capture.Entries, x => x is OperatorAbortRequested);
        Assert.Null(flight.Capture("nach Laufende", new { }));
    }

    [Theory]
    [InlineData("schrittlimit")]
    [InlineData("schleifenwaechter")]
    public async Task Safety_incident_includes_scheduled_snapshot_file(string kind)
    {
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var reports = new ConcurrentQueue<RunSafetyIncident>();
        var registry = new EmergencyRunRegistry();
        registry.SafetyIncident += reports.Enqueue;
        var group = Group("work");
        if (kind == "schrittlimit")
        {
            var step = new StepDefinition("slow", "slow", new DelegateAction(async ctx =>
            {
                await ctx.Clock.Delay(TimeSpan.FromSeconds(10), ctx.CancellationToken);
                return StepOutcome.Pass();
            }));
            step.Parameters[StepLimitOptions.Parameter] = "2";
            group.Add(step);
        }
        else
        {
            group.Repetition = Repetition.Endless;
            group.Add(Steps.Code("no-op", "no-op", _ => StepOutcome.Unrated()));
        }
        var run = ExecuteWith(Test(Group("loop").Add(group)), MemoryFlight(exports), registry, new(Runden: 10));
        Assert.Equal(ResultRating.Error, (await run.RunAsync().Within()).Rating);
        Assert.True(SpinWait.SpinUntil(() => !exports.IsEmpty, Kit.Timeout));
        var incident = Assert.Single(reports);
        Assert.Equal(kind, incident.Kind);
        Assert.Equal(Assert.Single(exports).Path, incident.FlightRecorderFile);
        Assert.Contains(Assert.Single(exports).Entries, x => x is RunTraceEntry { Kind: "flight-trigger", Payload: RunSafetyIncident });
    }

    [Fact]
    public async Task Unhandled_run_exception_is_recorded_without_changing_exception()
    {
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var group = Group("duplicate").Add(Steps.Rate("same", ResultRating.Pass), Steps.Rate("same", ResultRating.Pass));
        var run = ExecuteWith(Test(Group("loop").Add(group)), MemoryFlight(exports));
        await Assert.ThrowsAsync<InvalidOperationException>(() => run.RunAsync());
        Assert.True(SpinWait.SpinUntil(() => !exports.IsEmpty, Kit.Timeout));
        Assert.Contains("Unbehandelte Ausnahme", JsonSerializer.Serialize(Assert.Single(exports).Header));
    }

    [Fact]
    public async Task Emergency_writer_starts_only_after_shutdown_preparation_and_cannot_delay_completion()
    {
        var probe = new Probe();
        var project = new TestProject(Test(Group("loop").Add(probe.Gate("waiting"))));
        var resources = new ResourceManager();
        var coordinator = new StationCoordinator(StationSetup.Default(project, ["P1"]), resources);
        using var preparationGate = new ManualResetEventSlim();
        using var writerGate = new ManualResetEventSlim();
        var preparationEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flight = new FlightRecorder(100, new(), coordinator.Setup, "diagnose", "run", new { },
            write: (_, _, _) =>
            {
                writerEntered.TrySetResult();
                writerGate.Wait();
                writerDone.TrySetResult();
            });
        var run = ExecuteWith(project.Definition, flight, coordinator.EmergencyRuns);
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { })
        {
            CancelDeviceAccesses = () => { preparationEntered.TrySetResult(); preparationGate.Wait(); }
        };
        var task = run.RunAsync();
        try
        {
            await probe.WhenReached("waiting");
            Assert.True(emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.Now, "P1", "Test")));
            await preparationEntered.Task.Within();
            Assert.False(writerEntered.Task.IsCompleted);
            preparationGate.Set();
            var result = await emergency.Completion!.Within();
            await writerEntered.Task.Within();
            Assert.Single(result.FlightRecorderFiles);
            Assert.False(writerDone.Task.IsCompleted);
            Assert.Equal(ResultRating.Error, (await task.Within()).Rating);
        }
        finally
        {
            preparationGate.Set();
            writerGate.Set();
            probe.Release("waiting");
            if (writerEntered.Task.IsCompleted) await writerDone.Task.Within();
        }
    }

    [Fact]
    public async Task Simulated_variable_changes_measure_100000_updates()
    {
        // Warm both paths; measure actual engine runs without physical hardware or diagnostic writes.
        await Measure(1000, false);
        await Measure(1000, true);
        var samples = new List<(TimeSpan Baseline, TimeSpan Enabled)>();
        for (var i = 0; i < 5; i++) samples.Add((await Measure(100_000, false), await Measure(100_000, true)));
        var baseline = samples.Select(sample => sample.Baseline).Order().ElementAt(2);
        var enabled = samples.Select(sample => sample.Enabled).Order().ElementAt(2);
        BenchmarkOutput($"Flugschreiber-Messung 100000 Variablenänderungen: aus={baseline.TotalMilliseconds:F3} ms; an={enabled.TotalMilliseconds:F3} ms; Differenz={(enabled - baseline).TotalMilliseconds:F3} ms");
        Assert.True(enabled > TimeSpan.Zero);
        Assert.True(baseline > TimeSpan.Zero);
    }

    [Fact]
    public async Task Simulated_example_project_measures_realistic_overhead()
    {
        await MeasureExample(false);
        await MeasureExample(true);
        var samples = new List<((TimeSpan Elapsed, RunStatus Status) Baseline, (TimeSpan Elapsed, RunStatus Status) Enabled)>();
        for (var i = 0; i < 5; i++) samples.Add((await MeasureExample(false), await MeasureExample(true)));
        var baseline = samples.Select(sample => sample.Baseline).OrderBy(sample => sample.Elapsed).ElementAt(2);
        var enabled = samples.Select(sample => sample.Enabled).OrderBy(sample => sample.Elapsed).ElementAt(2);
        Assert.Equal(baseline.Status, enabled.Status);
        Assert.NotEqual(ResultRating.Error, enabled.Status.Rating);
        BenchmarkOutput($"Flugschreiber-Messung AC-Beispiel: aus={baseline.Elapsed.TotalMilliseconds:F3} ms; an={enabled.Elapsed.TotalMilliseconds:F3} ms; Differenz={(enabled.Elapsed - baseline.Elapsed).TotalMilliseconds:F3} ms");
    }

    private sealed class ExampleOperator : IOperatorInterface
    {
        public Task<object?> AskAsync(string runId, OperatorPrompt prompt, CancellationToken token)
            => Task.FromResult<object?>(prompt.Kind switch
            {
                OperatorPromptKind.Choice => prompt.AllowedValues![0],
                OperatorPromptKind.Input when prompt.InputType == VarType.String => "BENCH-SN",
                OperatorPromptKind.Input => "22",
                _ => true,
            });
    }

    private static async Task<(TimeSpan Elapsed, RunStatus Status)> MeasureExample(bool enabled)
    {
        var project = SampleProjects.AcPruefung();
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var flight = enabled ? new FlightRecorder(20_000, new(), new StationSetup(), "diagnose", "bench-example", new { },
            write: (path, header, entries) => exports.Enqueue((path, header, entries))) : null;
        var simulation = SampleProjects.CreateSimulation(project);
        var run = new TestRun(project.Definition, new TestRunOptions
        {
            Clock = new VirtualClock(), Hardware = simulation.Registry, Operator = new ExampleOperator(), DutLimit = 1,
            Trace = flight, FlightRecorder = flight
        });
        var watch = Stopwatch.StartNew();
        var status = await run.RunAsync().Within();
        watch.Stop();
        Assert.Empty(exports);
        return (watch.Elapsed, status);
    }

    private static async Task<TimeSpan> Measure(int count, bool enabled)
    {
        var exports = new ConcurrentQueue<(string Path, object Header, object[] Entries)>();
        var flight = enabled ? new FlightRecorder(20_000, new(), new StationSetup(), "diagnose", "bench", new { },
            write: (path, header, entries) => exports.Enqueue((path, header, entries))) : null;
        var loop = Group("loop").Var("i", VarType.Int, 0).Add(Steps.Code("updates", "updates", ctx =>
        {
            for (var i = 1; i <= count; i++) ctx.Set("i", (long)i);
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(loop), new TestRunOptions { Clock = new VirtualClock(), Trace = flight, FlightRecorder = flight });
        var watch = Stopwatch.StartNew();
        Assert.Equal(ResultRating.Pass, (await run.RunAsync().Within()).Rating);
        watch.Stop();
        Assert.Empty(exports);
        return watch.Elapsed;
    }
}
