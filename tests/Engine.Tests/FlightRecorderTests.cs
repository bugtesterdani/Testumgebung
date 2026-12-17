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
            var flight = new FlightRecorder(100, new(), new StationSetup(), dir.FullName, "run", new { Program = "Test" });
            var run = ExecuteWith(Dut(rating), flight);
            Assert.Equal(rating, (await run.RunAsync().Within()).Rating);
            if (rating != ResultRating.Error)
            {
                Assert.Empty(Directory.GetFiles(dir.FullName));
                return;
            }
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
        var baseline = await Measure(100_000, false);
        var enabled = await Measure(100_000, true);
        Console.WriteLine($"Flugschreiber-Messung 100000 Variablenänderungen: aus={baseline.TotalMilliseconds:F3} ms; an={enabled.TotalMilliseconds:F3} ms; Differenz={(enabled - baseline).TotalMilliseconds:F3} ms");
        Assert.True(enabled > TimeSpan.Zero);
        Assert.True(baseline > TimeSpan.Zero);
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
