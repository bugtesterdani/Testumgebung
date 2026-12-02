using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Instruments.Communication;
using Testumgebung.Persistence.Stations;
using Testumgebung.Persistence;
using Testumgebung.Presentation.ViewModels;

namespace Testumgebung.Engine.Tests;

public sealed class SafeStateIsolationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_device_is_attempted_despite_arbitrary_driver_errors(bool all)
    {
        var first = new Driver(_ => throw new CommunicationException("Verbindung defekt"));
        var second = new Driver(_ => throw new AggregateException(new IOException("Phase defekt")));
        var third = new Driver(_ => Task.CompletedTask);
        var coordinator = Coordinator(first, second, third);
        IReadOnlyList<string>? notification = null;
        coordinator.SafeStateFailed += problems => notification = problems;
        var problems = all ? await coordinator.SafeStateAllAsync() : await coordinator.SafeStateAsync("Platz");
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, item => item.Contains("Gerät 0") && item.Contains("Verbindung defekt"));
        Assert.Contains(problems, item => item.Contains("Gerät 1") && item.Contains("Phase defekt"));
        Assert.Equal(problems, notification);
        Assert.All(new[] { first, second, third }, driver => Assert.Equal(1, driver.Attempts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Synchronous_and_async_hangs_share_one_budget_and_late_results_do_not_change_it(bool lateFailure)
    {
        using var release = new ManualResetEventSlim();
        var asyncRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sync = new Driver(_ => { release.Wait(); return Task.CompletedTask; });
        var asynchronous = new Driver(_ => asyncRelease.Task);
        var coordinator = Coordinator(sync, asynchronous, new Driver(_ => { healthy.SetResult(); return Task.CompletedTask; }));
        var notifications = 0;
        coordinator.SafeStateFailed += _ => Interlocked.Increment(ref notifications);
        using var diagnostics = new LateTraceListener();
        Trace.Listeners.Add(diagnostics);
        var timer = Stopwatch.StartNew();
        try
        {
            var shutdown = coordinator.SafeStateAllAsync();
            await healthy.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var problems = await shutdown.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.InRange(timer.Elapsed.TotalSeconds, 4.5, 8);
            Assert.Equal(2, problems.Count);
            Assert.All(problems, item => Assert.Contains("Zeitlimit", item));
            release.Set();
            if (lateFailure) asyncRelease.SetException(new IOException("später Fehler"));
            else asyncRelease.SetResult();
            await Task.WhenAll(sync.Completed.Task, asynchronous.Completed.Task).WaitAsync(TimeSpan.FromSeconds(2));
            await diagnostics.Completed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Contains(diagnostics.Lines, line => line.Contains(lateFailure ? "später Fehler" : "nachträglich beendet"));
            Assert.Equal(2, problems.Count);
            Assert.Equal(1, notifications);
        }
        finally { release.Set(); asyncRelease.TrySetResult(); Trace.Listeners.Remove(diagnostics); }
    }

    [Fact]
    public async Task Cooperative_timeout_and_outer_cancellation_are_reported_per_device()
    {
        var coordinator = Coordinator(new Driver(token => Task.Delay(Timeout.Infinite, token)));
        Assert.Contains("Zeitlimit", Assert.Single(await coordinator.SafeStateAllAsync()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var problems = await coordinator.SafeStateAllAsync(cancellation.Token);
        Assert.Single(problems);
        Assert.DoesNotContain("Zeitlimit", problems[0]);
    }

    [Fact]
    public async Task Three_phase_errors_are_instrument_errors_and_other_phases_are_attempted()
    {
        var bad = new Driver(_ => throw new CommunicationException("L1 defekt"));
        var good = new Driver(_ => Task.CompletedTask);
        using var three = new ThreePhaseAcSource("three", [bad, good, good]);
        var error = await Assert.ThrowsAsync<InstrumentException>(() => three.SafeStateAsync(default));
        Assert.IsType<AggregateException>(error.InnerException);
        Assert.Contains("L1 defekt", error.Message);
        Assert.Equal(2, good.Attempts);
        var problems = await Coordinator(three).SafeStateAllAsync();
        Assert.Contains("L1 defekt", Assert.Single(problems));
    }

    [Fact]
    public async Task Three_phase_synchronous_hang_does_not_delay_other_phases()
    {
        using var release = new ManualResetEventSlim();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new Driver(_ => { release.Wait(); return Task.CompletedTask; });
        using var three = new ThreePhaseAcSource("three", [blocked, new Driver(_ => { reached.SetResult(); return Task.CompletedTask; }), new Driver(_ => Task.CompletedTask)]);
        var shutdown = three.SafeStateAsync(default);
        try { await reached.Task.WaitAsync(TimeSpan.FromSeconds(2)); }
        finally { release.Set(); }
        await shutdown.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task View_model_converts_unexpected_shutdown_exceptions_to_problems()
    {
        var coordinator = Coordinator(new Driver(_ => throw new IOException("Gerätefehler")));
        coordinator.SafeStateFailed += _ => throw new ApplicationException("Unerwarteter Abschaltfehler");
        var project = new TestProject(Kit.Test(Kit.Group("loop")));
        var station = new StationViewModel("Platz", () => project, coordinator.Resources, coordinator: coordinator);
        var method = typeof(StationViewModel).GetMethod("SafeStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var problems = await (Task<IReadOnlyList<string>>)method.Invoke(station, null)!;
        Assert.Equal("Unerwarteter Abschaltfehler", Assert.Single(problems));
    }

    [Fact]
    public async Task Daqmx_attempts_remaining_analog_and_digital_outputs_after_channel_errors()
    {
        var api = DispatchProxy.Create<IDaqmxApi, FaultingDaqApi>();
        var proxy = (FaultingDaqApi)api;
        using var device = new DaqmxDevice("Dev1", api, DaqIoTests.Options(("Sichere Ausgänge", "Dev1/port1/line0=0;Dev1/port1/line1=0")));
        await device.WriteAsync("Dev1/ao1", 3, default);
        await device.WriteAsync("Dev1/port1/line1", 1, default);
        var error = await Assert.ThrowsAsync<InstrumentException>(() => device.SafeStateAsync(default));
        Assert.Contains("ao0", error.Message);
        Assert.Equal(2, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
        Assert.Equal(0, proxy.Simulator.AoValue(1));
        Assert.Equal(0, proxy.Simulator.DoValue(1));
        Assert.Contains(proxy.Simulator.Calls, item => item.Contains("Dev1/port1/line1"));
        Assert.Equal(0, proxy.Simulator.OpenTasks);
    }

    [Theory]
    [InlineData("Chroma", "OUTP:REL OFF")]
    [InlineData("EtEaq", "SOUR OFF")]
    public async Task Second_shutdown_command_gets_a_fresh_token_after_first_gate_timeout(string kind, string second)
    {
        await using var lab = new SimulatedLab();
        using var session = new ScpiSession(lab.AcSource.Resource);
        using ScpiInstrument device = kind == "Chroma" ? new Chroma61602Source(session) : new EtEaq1000Source("EAQ-1000", session);
        session.CheckErrors = false;
        var gate = Field<SemaphoreSlim>(session, "_gate");
        await gate.WaitAsync();
        var shutdown = device.SafeStateAsync(default);
        try { await Task.Delay(TimeSpan.FromMilliseconds(5300)); }
        finally { gate.Release(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => shutdown.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Contains(session.Log, line => line.Contains("→ " + second));
    }

    [Fact]
    public async Task Custom_shutdown_does_not_wait_forever_for_session_gate()
    {
        await using var lab = new SimulatedLab();
        using var session = new ScpiSession(lab.AcSource.Resource);
        using var device = new CustomTextInstrument(new CustomDeviceProfile
        {
            Id = "fixture", Name = "fixture", SafeCommands = "OUTP OFF",
            Channels = [new() { Name = "OUT", Unit = "bool", Min = 0, Max = 1, WriteCommand = "OUTP {value}" }]
        }, session);
        var gate = Field<SemaphoreSlim>(session, "_gate");
        await gate.WaitAsync();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.SafeStateAsync(default).WaitAsync(TimeSpan.FromSeconds(7)));
        }
        finally { gate.Release(); }
    }

    [Fact]
    public async Task Daq_io_gate_wait_is_bounded_named_and_cancellable()
    {
        using var device = new DaqIoDevice(DaqModels.Simulation, "T7", "blocked-gate", DaqIoTests.Options(("Sichere Ausgänge", "DAC0=0")));
        var gate = Field<SemaphoreSlim>(device, "_gate");
        await gate.WaitAsync();
        try
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(() => device.ReadAsync("AIN0", default).WaitAsync(TimeSpan.FromSeconds(7)));
            Assert.Contains(device.Name, error.Message);
            using var cancel = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.ReadAsync("AIN0", cancel.Token));
            using var safeCancel = new CancellationTokenSource(50);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => device.SafeStateAsync(safeCancel.Token));
            Assert.Throws<TimeoutException>(() => device.GetCapabilities("AIN0"));
        }
        finally { gate.Release(); }
        await device.WriteAsync("DAC0", 1, default);
    }

    private static StationCoordinator Coordinator(params IHardwareAdapter[] drivers)
    {
        var setup = new StationSetup
        {
            Devices = drivers.Select((_, index) => new DeviceConfig { Id = $"d{index}", Name = $"Gerät {index}", Shared = true }).ToList(),
            Stations = [new StationConfig { Name = "Platz", Resources = drivers.Select((_, index) => new ResourceAssignment { Name = $"r{index}", Device = $"d{index}", Channel = "OUT" }).ToList() }]
        };
        var coordinator = new StationCoordinator(setup, new ResourceManager());
        var storage = Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices");
        for (var index = 0; index < drivers.Length; index++) storage.Add($"d{index}", drivers[index]);
        return coordinator;
    }

    internal static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance)!;

    private sealed class Driver(Func<CancellationToken, Task> safe) : IInstrumentDriver
    {
        public int Attempts;
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "fixture";
        public string Adapter => "fixture";
        public string Model => "fixture";
        public string Resource => "fixture";
        public IReadOnlyList<InstrumentChannel> Channels => [];
        public IReadOnlyList<string> Log => [];
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Task.FromResult(0d);
        public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => Task.CompletedTask;
        public async Task SafeStateAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Attempts);
            try { await safe(token); }
            finally { Completed.TrySetResult(); }
        }
        public Task<InstrumentProbe> ProbeAsync(CancellationToken token) => Task.FromResult(new InstrumentProbe(true, "fixture", [], []));
        public void Dispose() { }
    }

    public class FaultingDaqApi : DispatchProxy
    {
        public SimulatedDaqmxApi Simulator { get; } = new(false);
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is "CreateAOVoltageChan" or "CreateDOChan" && args![1] is string channel &&
                (channel.EndsWith("ao0", StringComparison.Ordinal) || channel.EndsWith("line0", StringComparison.Ordinal)))
                throw new InstrumentException("Fehler auf " + channel);
            try { return targetMethod.Invoke(Simulator, args); }
            catch (TargetInvocationException error) { ExceptionDispatchInfo.Capture(error.InnerException!).Throw(); throw; }
        }
    }

    private sealed class LateTraceListener : TraceListener
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        public readonly TaskCompletionSource Completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (message?.Contains("sicherer Zustand nach Zeitlimit", StringComparison.Ordinal) != true) return;
            Lines.Enqueue(message);
            if (Lines.Count >= 2) Completed.TrySetResult();
        }
    }
}
