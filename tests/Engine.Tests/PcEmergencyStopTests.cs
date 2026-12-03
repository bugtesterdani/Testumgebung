using System.Collections.Concurrent;
using Testumgebung.Contracts;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using Testumgebung.Hardware;
using Testumgebung.Persistence.Results;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Instruments.Communication;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class PcEmergencyStopTests
{
    [Fact]
    public async Task A_hanging_device_and_failed_extensions_do_not_prevent_other_devices_from_switching_off()
    {
        using var release = new ManualResetEventSlim();
        var setup = new StationSetup
        {
            Sicherheit = new() { Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 5, GnadenfristProzesse = 1 } },
            Devices = [new() { Id = "hang", Name = "Hänger", Shared = true }, new() { Id = "bad", Name = "Fehlergerät", Shared = true }, new() { Id = "good", Name = "Gesunde Quelle", Shared = true }],
            Stations = [new() { Name = "A", Resources = [new() { Name = "R", Device = "hang", Channel = "OUT" }] }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var pool = SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices");
        var good = new Probe("Gesunde Quelle", _ => Task.CompletedTask);
        pool.Add("hang", new Probe("Hänger", _ => { release.Wait(); return Task.CompletedTask; }));
        pool.Add("bad", new Probe("Fehlergerät", _ => throw new CommunicationException("Verbindung defekt")));
        pool.Add("good", good);
        var errors = new ConcurrentQueue<Exception>();
        var emergency = new EmergencyStop(coordinator, () => { }, errors.Enqueue)
        { StopHardwareHeartbeat = () => throw new IOException("Herzschlag defekt"), CancelDeviceAccesses = () => throw new IOException("Abbruch defekt") };
        try
        {
            emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Fixture"));
            var stopped = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.Equal(2, good.Attempts);
            Assert.Contains(stopped.Problems, problem => problem.Contains("Hänger"));
            Assert.Contains(stopped.Problems, problem => problem.Contains("Fehlergerät"));
            Assert.Contains(stopped.Problems, problem => problem.Contains("Herzschlag defekt"));
            Assert.Contains(stopped.Problems, problem => problem.Contains("Abbruch defekt"));
            Assert.True(emergency.Acknowledge("Werker", "Geräte physisch getrennt"));
            Assert.NotNull(coordinator.TryBeginRun("A", Test(Group("loop"))));
            Assert.Throws<InvalidOperationException>(() => coordinator.Pool.Reset());
        }
        finally { release.Set(); }
    }

    private sealed class Probe(string name, Func<CancellationToken, Task> stop) : IHardwareAdapter, ISafeStateAdapter
    {
        public int Attempts;
        public string Name => name;
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken token) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken token) => Task.CompletedTask;
        public Task SafeStateAsync(CancellationToken token) { Interlocked.Increment(ref Attempts); return stop(token); }
    }

    [Fact]
    public async Task All_stations_detach_devices_stop_twice_and_only_a_reasoned_acknowledgement_unblocks_the_pc()
    {
        var settings = new EmergencyStopOptions { JeGeraet = 1, Gesamtbudget = 5, GnadenfristProzesse = 1 };
        var setup = new StationSetup
        {
            Sicherheit = new() { Notabschaltung = settings },
            Devices = [new() { Id = "a", Name = "Quelle A", Adapter = StationSetup.SimulationAdapter }, new() { Id = "b", Name = "Quelle B", Adapter = StationSetup.SimulationAdapter }],
            Stations = [new() { Name = "A" }, new() { Name = "B" }]
        };
        var resources = new ResourceManager();
        var coordinator = new StationCoordinator(setup, resources);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorded = new ConcurrentQueue<ResultRun>();
        var logs = new ConcurrentQueue<Exception>();
        var stopWorkers = 0;
        var emergency = new EmergencyStop(coordinator, () => Interlocked.Increment(ref stopWorkers), logs.Enqueue);
        var runs = new List<(TestRun Run, Task<RunStatus> Task, TaskCompletionSource Entered, SimulationAdapter Adapter, TaskCompletionSource<Exception?> Late)>();
        foreach (var name in new[] { "A", "B" })
        {
            var adapter = (SimulationAdapter)coordinator.Pool.Get(setup, name, name.ToLowerInvariant());
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dut = Group("dut" + name).Add(new StepDefinition("hang" + name, "hang", new DelegateAction(async context =>
            {
                await context.WriteAsync("OUT", 1); entered.SetResult();
                await release.Task;
                try { await context.WriteAsync("OUT", 1); late.SetResult(null); }
                catch (Exception ex) { late.SetResult(ex); }
                return StepOutcome.Pass();
            })));
            dut.IsDutRun = true; dut.Var("Kennung", VarType.String, name); dut.Resources.Add("OUT");
            dut.ExitGroup = Group("exit" + name).Add(Steps.Rate("exit-step" + name, ResultRating.Pass));
            var run = new TestRun(Test(Group("loop").Add(dut)), new()
            {
                StationName = name, EmergencyRegistry = coordinator.EmergencyRuns, EmergencyStop = settings,
                Debugger = new DebugController(),
                Hardware = new HardwareRegistry().Bind("OUT", adapter, "OUT", true, name), Resources = resources
            });
            var recorder = new ResultRecorder(run); recorder.RunRecorded += recorded.Enqueue;
            runs.Add((run, run.RunAsync(), entered, adapter, late));
        }
        try
        {
            await Task.WhenAll(runs.Select(item => item.Entered.Task)).WaitAsync(TimeSpan.FromSeconds(2));
            var cause = new EmergencyCause(EmergencyTrigger.Test, DateTimeOffset.UtcNow, "A", "Hänger");
            Assert.True(emergency.Trigger(cause));
            Assert.False(emergency.Trigger(cause));
            Assert.Throws<StationSetupException>(() => coordinator.Pool.Get(setup, "A", "a"));
            Assert.False(emergency.Acknowledge("Werker", ""));
            var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(result.Problems);
            Assert.Equal(1, stopWorkers);
            foreach (var item in runs)
            {
                Assert.Equal(ResultRating.Error, (await item.Task.WaitAsync(TimeSpan.FromSeconds(2))).Rating);
                Assert.Equal(0, item.Adapter.GetOutput("OUT"));
                Assert.True(item.Adapter.OutputLog.Count(line => line.Contains("Sicherer Zustand")) >= 2);
                Assert.DoesNotContain(item.Run.Events.OfType<StepStarted>(), started => started.NodeId.StartsWith("exit-step", StringComparison.Ordinal));
            }
            Assert.Equal(2, recorded.Count);
            Assert.DoesNotContain(resources.Snapshot(), ownership => ownership.OwnerRunId is not null);
            string? audit = null; coordinator.EmergencyAcknowledged += text => audit = text;
            Assert.True(emergency.Acknowledge("Werker", "Alle Ausgänge geprüft"));
            Assert.Contains("Alle Ausgänge geprüft", audit);
            Assert.False(coordinator.Pool.EmergencyLocked);
            Assert.False(emergency.IsActive);
            release.TrySetResult();
            foreach (var item in runs)
            {
                Assert.IsType<EmergencyStopException>(await item.Late.Task.WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.Equal(0, item.Adapter.GetOutput("OUT"));
            }
            Assert.Equal(2, recorded.Count);
            Assert.True(SpinWait.SpinUntil(() => logs.Any(error => error.Message.Contains("ignoriert")), 1000));
        }
        finally { release.TrySetResult(); }
    }
}
