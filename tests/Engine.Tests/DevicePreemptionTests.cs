using System.Diagnostics;
using Testumgebung.Contracts;
using Testumgebung.Hardware;
using Testumgebung.Instruments;
using Testumgebung.Instruments.Communication;
using Testumgebung.Persistence.Stations;
using Testumgebung.Presentation;
using Testumgebung.Domain.Definitions;
using Testumgebung.Engine.Blocks;
using static Testumgebung.Engine.Tests.Kit;

namespace Testumgebung.Engine.Tests;

public sealed class DevicePreemptionTests
{
    [Fact]
    public async Task Transport_open_finishing_after_preemption_is_closed_before_any_write()
    {
        using var inner = new BlockedTransport { BlockOpen = true };
        using var transport = new PreemptibleStreamTransport(inner);
        var opening = transport.OpenAsync(default);
        await inner.OpenEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        transport.Preempt("Fixture");
        inner.OpenRelease.TrySetResult();
        await Assert.ThrowsAsync<CommunicationException>(() => opening.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(inner.Closed); Assert.Equal(2, inner.Closes);
        await Assert.ThrowsAsync<CommunicationException>(() => transport.WriteAsync(new byte[] { 1 }, default));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Late_bus_open_is_closed_again_instead_of_starting_an_old_reader(bool can)
    {
        using var backend = new LateOpenBus();
        var options = DaqIoTests.Options(("Sicherer Zustand", "0x10 00"));
        using IInstrumentDriver driver = can
            ? new CanDevice(CanDevice.VirtualAdapter, "late-open", options, backend)
            : new LinDevice(LinDevice.VirtualAdapter, "late-open", options, backend);
        var probe = Task.Run(() => driver.ProbeAsync(default));
        try
        {
            Assert.True(backend.Entered.Wait(TimeSpan.FromSeconds(2)));
            ((IPreemptibleAdapter)driver).Preempt("Fixture");
            Assert.Equal(0, backend.Closes);
            using (HardwareExecution.EnterEmergency())
                await Assert.ThrowsAsync<InstrumentException>(() => driver.SafeStateAsync(default));
            Assert.Equal(0, backend.Closes);
            backend.Release.Set();
            await Assert.ThrowsAsync<InstrumentException>(() => probe.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(backend.Opened); Assert.Equal(1, backend.Closes);
            using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
            Assert.Equal(1, backend.Closes);
        }
        finally { backend.Release.Set(); }
    }
    [Fact]
    public async Task Modbus_preemption_drops_silent_socket_and_safe_state_uses_new_connection()
    {
        var backend = new SimulatedModbusDut("HR0=5");
        await using var server = new ModbusTcpSimulatorServer(backend) { Silent = true };
        using var driver = new ModbusDevice(ModbusDevice.TcpAdapter, $"127.0.0.1:{server.Port}", DaqIoTests.Options(("Sicherer Zustand", "HR0=0")), timeoutMs: 60000);
        var reading = driver.ReadAsync("1/HR0", default);
        await Task.Delay(50);
        driver.Preempt("Fixture");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => reading.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsNotType<TimeoutException>(error);
        server.Silent = false;
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        Assert.Equal(0, await driver.ReadAsync("1/HR0", default));
    }

    [Fact]
    public async Task Can_preemption_wakes_pending_receiver_and_safe_frames_use_a_new_backend()
    {
        var bus = "preempt-" + Guid.NewGuid();
        using var observer = new CanDevice(CanDevice.VirtualAdapter, bus, new());
        await observer.ProbeAsync(default);
        using var driver = new CanDevice(CanDevice.VirtualAdapter, bus, DaqIoTests.Options(("Sicherer Zustand", "0x123 00")));
        var pending = driver.ReceiveAsync("", new CanFilter(0x456), TimeSpan.FromMinutes(1), default);
        driver.Preempt("Fixture");
        await Assert.ThrowsAsync<InstrumentException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        var safe = await observer.ReceiveAsync("", new CanFilter(0x123), TimeSpan.FromSeconds(2), default);
        Assert.Equal(new byte[] { 0 }, safe.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Can_replacement_receivers_do_not_inherit_buffered_frames(bool receiveAny)
    {
        var bus = "buffer-generation-" + Guid.NewGuid();
        using var sender = new CanDevice(CanDevice.VirtualAdapter, bus, new());
        using var receiver = new CanDevice(CanDevice.VirtualAdapter, bus, new());
        await receiver.ProbeAsync(default);
        await sender.SendAsync("", new CanFrame(0x456, [1]), default);
        Assert.True(SpinWait.SpinUntil(() => receiver.ProbeAsync(default).GetAwaiter().GetResult().Details.Contains("1 Rahmen im Empfangspuffer"), TimeSpan.FromSeconds(2)));
        receiver.Preempt("Fixture");
        var pending = receiveAny
            ? receiver.ReceiveAnyAsync("", [new CanFilter(0x456), new CanFilter(0x457)], TimeSpan.FromSeconds(2), default)
            : receiver.ReceiveAsync("", new CanFilter(0x456), TimeSpan.FromSeconds(2), default);
        Assert.False(pending.IsCompleted);
        await sender.SendAsync("", new CanFrame(0x456, [2]), default);
        var received = await pending.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new byte[] { 2 }, received.Data);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Can_preemption_interrupts_every_pending_receiver_and_leaves_the_new_generation_available(bool callerToken)
    {
        using var caller = new CancellationTokenSource();
        var token = callerToken ? caller.Token : CancellationToken.None;
        using var driver = new CanDevice(CanDevice.VirtualAdapter, "all-receivers-" + Guid.NewGuid(), new());
        var pending = Enumerable.Range(0, 8).Select(index => index % 2 == 0
            ? driver.ReceiveAsync("", new CanFilter(0x456), TimeSpan.FromMinutes(1), token)
            : driver.ReceiveAnyAsync("", [new CanFilter(0x456), new CanFilter(0x457)], TimeSpan.FromMinutes(1), token)).ToArray();
        Assert.All(pending, receive => Assert.False(receive.IsCompleted));
        driver.Preempt("Fixture");
        await Task.WhenAll(pending.Select(receive => Assert.ThrowsAsync<InstrumentException>(() => receive.WaitAsync(TimeSpan.FromSeconds(2)))));
        Assert.False(caller.IsCancellationRequested);

        var next = driver.ReceiveAsync("", new CanFilter(0x456), TimeSpan.FromMinutes(1), token);
        Assert.False(next.IsCompleted);
        if (callerToken)
        {
            caller.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(2)));
            next = driver.ReceiveAsync("", new CanFilter(0x456), TimeSpan.FromMinutes(1), default);
            Assert.False(next.IsCompleted);
        }
        driver.Preempt("Next generation");
        await Assert.ThrowsAsync<InstrumentException>(() => next.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Lin_preemption_closes_blocked_backend_and_safe_state_reopens()
    {
        using var backend = new BlockedLin();
        using var driver = new LinDevice(LinDevice.VirtualAdapter, "fixture", DaqIoTests.Options(("Sicherer Zustand", "0x10 00")), backend);
        var reading = Task.Run(() => driver.RequestAsync("", 0x11, 1, LinChecksum.Enhanced, TimeSpan.FromMinutes(1), default));
        Assert.True(backend.Entered.Wait(TimeSpan.FromSeconds(2)));
        driver.Preempt("Fixture");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => reading.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsNotType<TimeoutException>(error);
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        Assert.True(backend.Released.IsSet);
    }

    [Fact]
    public async Task Daq_io_safe_state_can_use_a_fresh_confirmed_session_while_old_call_ignores_close()
    {
        using var first = new BlockedDaq(); using var second = new BlockedDaq();
        var opens = 0;
        using var driver = new DaqIoDevice(DaqModels.LabJack, "T7", "preempt-fixture", DaqIoTests.Options(("Sichere Ausgänge", "DAC0=0")),
            () => Interlocked.Increment(ref opens) == 1 ? first : second);
        var old = driver.ReadAsync("AIN0", default);
        try
        {
            Assert.True(first.Entered.Wait(TimeSpan.FromSeconds(2)));
            using (HardwareExecution.EnterEmergency())
            using (var deadline = new CancellationTokenSource(50))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => driver.SafeStateAsync(deadline.Token));
            Assert.Equal(5, first.Output);
            driver.Preempt("Fixture");
            using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
            Assert.Equal(0, second.Output); Assert.True(first.Closed); Assert.False(old.IsCompleted);
            first.Release.Set();
            await Assert.ThrowsAsync<InstrumentException>(() => old.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally { first.Release.Set(); }
    }

    [Fact]
    public async Task Simulated_daq_preemption_requires_no_native_handle_and_keeps_safe_state_available()
    {
        using var driver = new DaqIoDevice(DaqModels.Simulation, "T7", "preempt-simulation", DaqIoTests.Options(("Sichere Ausgänge", "DAC0=0")));
        await driver.WriteAsync("DAC0", 3, default);
        driver.Preempt("Fixture");
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        Assert.NotEmpty(driver.Channels);
    }

    [Fact]
    public void Exclusive_session_is_not_reopened_before_close_is_confirmed()
    {
        var session = new PreemptibleSession<object>(() => new(), (_, _) => throw new IOException("close failed"), requiresClosed: true);
        _ = session.Value;
        Assert.Throws<IOException>(() => session.Preempt("Fixture"));
        var error = Assert.Throws<InstrumentException>(() => session.Value);
        Assert.Contains("noch nicht bestätigt", error.Message);
    }

    [Fact]
    public async Task Preemption_during_exclusive_open_defers_reopening_and_closes_the_late_handle()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var closed = 0;
        var session = new PreemptibleSession<object>(() => { entered.Set(); release.Wait(); return new(); }, (_, _) => Interlocked.Increment(ref closed), requiresClosed: true);
        var opening = Task.Run(() => { using var access = session.Enter(); return session.Value; });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            session.Preempt("Fixture");
            Assert.Throws<InstrumentException>(() => session.Value);
            release.Set();
            await Assert.ThrowsAsync<InstrumentException>(() => opening.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, closed);
            _ = session.Value;
            session.DisposeCurrent(_ => Interlocked.Increment(ref closed));
            Assert.Equal(2, closed);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Fenced_old_run_cannot_write_after_its_preempted_read_returns()
    {
        var old = new BlockedIo(); var fresh = new BlockedIo { Immediate = true };
        var count = 0;
        using var driver = new CustomTextInstrument(new()
        {
            Id = "preempt", Name = "Fixture", SafeCommands = "OUTP OFF",
            Channels = [new() { Name = "OUT", Unit = "V", Min = 0, Max = 10, ReadQuery = "MEAS?", WriteCommand = "OUTP {value}" }]
        }, new ScpiSession(() => Interlocked.Increment(ref count) == 1 ? old : fresh) { CheckErrors = false });
        var late = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var step = new StepDefinition("read", "read", new DelegateAction(async context =>
        {
            try { await context.ReadAsync("OUT"); } catch (Exception) { }
            try { await context.WriteAsync("OUT", 5); late.TrySetResult(null); }
            catch (Exception ex) { late.TrySetResult(ex); }
            return StepOutcome.Pass();
        }));
        var run = new TestRun(Test(Group("loop").Add(step)), new() { Hardware = new HardwareRegistry().Bind("OUT", driver, "OUT") });
        var running = run.RunAsync();
        await old.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        run.EmergencyStop(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Fixture"));
        driver.Preempt("Fixture");
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        old.Reply.TrySetResult(new("1\n"u8.ToArray(), true));
        await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.IsType<EmergencyStopException>(await late.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.DoesNotContain("OUTP 5\n", fresh.Writes);
    }

    [Fact]
    public async Task Socket_preemption_interrupts_read_and_safe_state_reconnects()
    {
        var bench = new SimulatedBench { AcOn = true };
        var simulator = new AcSourceSimulator("AC6802B", bench) { ResponseDelay = TimeSpan.FromMinutes(1) };
        await using var server = new ScpiSimulatorServer(simulator);
        using var session = new ScpiSession(server.Resource, TimeSpan.FromMinutes(2));
        using var driver = new KeysightAc6800Source("AC6802B", session);
        var read = session.QueryAsync("*IDN?");
        await Until(() => simulator.Received.Contains("*IDN?"));
        var elapsed = Stopwatch.StartNew();
        driver.Preempt("Fixture");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => read.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsNotType<TimeoutException>(error);
        simulator.ResponseDelay = TimeSpan.Zero;
        using var emergency = HardwareExecution.EnterEmergency();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await driver.SafeStateAsync(deadline.Token);
        Assert.False(bench.AcOn);
        Assert.InRange(elapsed.Elapsed.TotalSeconds, 0, 3);
    }

    [Fact]
    public async Task Uncooperative_old_session_cannot_use_new_session_or_block_shutdown()
    {
        var first = new BlockedIo();
        var second = new BlockedIo { Immediate = true };
        var calls = 0;
        using var session = new ScpiSession(() => Interlocked.Increment(ref calls) == 1 ? first : second) { CheckErrors = false };
        var old = session.QueryAsync("OLD?");
        await first.Entered.Task;
        session.Preempt("Fixture");
        using (HardwareExecution.EnterEmergency()) await session.WriteAsync("OUTP OFF");
        Assert.Equal(["OUTP OFF\n"], second.Writes);
        Assert.False(old.IsCompleted);
        first.Reply.TrySetResult(new("old\n"u8.ToArray(), true));
        await Assert.ThrowsAsync<InstrumentException>(() => old);
        Assert.DoesNotContain("SYST:ERR?\n", second.Writes);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Serial_close_interrupts_a_blocked_transport_receive()
    {
        using var transport = new BlockedTransport();
        using var io = new SerialInstrumentIo("COM99", transport, "LF");
        var reading = io.ReadAsync(TimeSpan.FromMinutes(1), default);
        await transport.Entered.Task;
        io.Preempt("Fixture");
        await Assert.ThrowsAsync<InstrumentException>(() => reading.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.True(transport.Closed);
    }

    [Fact]
    public async Task Daqmx_capture_is_stopped_and_safe_analog_and_digital_outputs_are_set()
    {
        var api = new SimulatedDaqmxApi(false);
        using var driver = new DaqmxDevice("Dev1", api, DaqIoTests.Options(("Starttrigger", "/Dev1/PFI0"), ("Sichere Ausgänge", "Dev1/port1/line0=0")));
        await driver.WriteAsync("Dev1/ao0", 5, default);
        await driver.WriteAsync("Dev1/port1/line0", 1, default);
        var capture = driver.CaptureAsync(["Dev1/ai0"], 1000, 1000, default);
        await Until(() => api.OpenTasks > 0);
        driver.Preempt("Fixture");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => capture.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.IsNotType<TimeoutException>(error);
        using (HardwareExecution.EnterEmergency()) await driver.SafeStateAsync(default);
        Assert.Equal(0, await driver.ReadAsync("Dev1/ai0", default));
        Assert.Equal(0, await driver.ReadAsync("Dev1/port0/line0", default));
        Assert.Equal(0, api.OpenTasks);
    }

    [Fact]
    public void Logical_daqmx_handle_cannot_address_a_new_task_after_preemption()
    {
        var api = new PreemptibleDaqmxApi(new SimulatedDaqmxApi(false));
        var old = api.CreateTask("old");
        api.Preempt("Fixture");
        var fresh = api.CreateTask("fresh");
        Assert.NotEqual(old, fresh);
        Assert.Throws<InstrumentException>(() => api.CreateDOChan(old, "Dev1/port1/line0"));
        api.CreateDOChan(fresh, "Dev1/port1/line0");
        api.WriteDigitalLines(fresh, [0], 1);
        api.ClearTask(old); api.ClearTask(fresh);
    }

    [Fact]
    public async Task Preemption_runs_before_safe_state_and_errors_or_hangs_do_not_block_other_devices()
    {
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        var good = new Probe(() => { });
        var failed = new Probe(() => throw new IOException("Unterbrechen defekt"));
        var hanging = new Probe(() => { try { release.Wait(); } finally { finished.Set(); } });
        var coordinator = new StationCoordinator(new() { Sicherheit = new() { Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 5, GnadenfristProzesse = 0 } } }, new ResourceManager());
        var devices = SafeStateIsolationTests.Field<Dictionary<string, IHardwareAdapter>>(coordinator.Pool, "_devices");
        devices.Add("good", good); devices.Add("bad", failed); devices.Add("hang", hanging);
        var emergency = new EmergencyStop(coordinator, () => { }, _ => { });
        try
        {
            var elapsed = Stopwatch.StartNew();
            emergency.Trigger(new(EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "Fixture"));
            var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.True(good.Interrupted); Assert.Equal(2, good.SafeCalls);
            Assert.Contains(result.Problems, problem => problem.Contains("Unterbrechen defekt"));
            Assert.Contains(result.Problems, problem => problem.Contains("hang") && problem.Contains("Zeitlimit"));
            Assert.InRange(elapsed.Elapsed.TotalSeconds, .8, 3.5);
            Assert.Throws<ArgumentOutOfRangeException>(() => coordinator.PreemptAllEmergency("bad", TimeSpan.FromSeconds(-1)));
        }
        finally { release.Set(); Assert.True(finished.Wait(TimeSpan.FromSeconds(2))); }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(10, stop.Token);
    }
    private sealed class BlockedIo : IInstrumentIo
    {
        public string Resource => "fixture";
        public bool Immediate;
        public readonly List<string> Writes = [];
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<IoChunk> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WriteAsync(byte[] data, TimeSpan timeout, CancellationToken token) { Writes.Add(System.Text.Encoding.ASCII.GetString(data)); return Task.CompletedTask; }
        public Task<IoChunk> ReadAsync(TimeSpan timeout, CancellationToken token) { Entered.TrySetResult(); return Immediate ? Task.FromResult(new IoChunk("0\n"u8.ToArray(), true)) : Reply.Task; }
        public Task ClearAsync(CancellationToken token) => Task.CompletedTask;
        public void Dispose() { }
    }
    private sealed class BlockedTransport : IStreamTransport
    {
        public string Description => "Fixture";
        public bool IsOpen => !Closed;
        public bool Closed;
        public bool BlockOpen;
        public int Closes;
        public readonly TaskCompletionSource OpenEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource OpenRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> _reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task OpenAsync(CancellationToken token)
        {
            if (!BlockOpen) return;
            OpenEntered.TrySetResult(); await OpenRelease.Task; Closed = false;
        }
        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token) => Task.CompletedTask;
        public Task<int> ReadAsync(Memory<byte> buffer, TimeSpan timeout, CancellationToken token) { Entered.TrySetResult(); return _reply.Task; }
        public void DiscardInput() { }
        public void Close() { Closes++; Closed = true; _reply.TrySetException(new CommunicationException("Empfang unterbrochen")); }
        public void Dispose() => Close();
    }
    private sealed class Probe(Action interrupt) : IHardwareAdapter, ISafeStateAdapter, IPreemptibleAdapter
    {
        public string Name => "Fixture";
        public bool Interrupted;
        public int SafeCalls;
        public void Preempt(string reason) { Interrupted = true; interrupt(); }
        public Task SafeStateAsync(CancellationToken token) { Assert.True(Interrupted); Interlocked.Increment(ref SafeCalls); return Task.CompletedTask; }
        public ChannelCapabilities GetCapabilities(string channel) => new("V", 0, 10);
        public Task<double> ReadAsync(string channel, CancellationToken token) => Task.FromResult(0.0);
        public Task WriteAsync(string channel, double value, CancellationToken token) => Task.CompletedTask;
    }

    private sealed class BlockedLin : ILinBackend
    {
        public readonly ManualResetEventSlim Entered = new(), Released = new();
        public string Description => "Fixture";
        public void Open(int baudrate) { }
        public byte[]? Request(byte id, int length, LinChecksum checksum, int timeoutMs) { Entered.Set(); Released.Wait(); throw new CommunicationException("closed"); }
        public void Publish(byte id, byte[] data, LinChecksum checksum) { }
        public string Status() => "Fixture";
        public void Close() => Released.Set();
        public void Dispose() { Released.Set(); Entered.Dispose(); Released.Dispose(); }
    }
    private sealed class BlockedDaq : IDaqIoSession, IPreemptibleAdapter
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public bool Closed;
        public double Output = 5;
        public string Identity => "Fixture";
        public IReadOnlyList<InstrumentChannel> Channels => [new("AIN0", "V", 0, 10, ChannelAccess.Read, ""), new("DAC0", "V", 0, 5, ChannelAccess.Write, "")];
        public double Read(string channel) { Entered.Set(); Release.Wait(); return 1; }
        public void Write(string channel, double value) => Output = value;
        public void Preempt(string reason) => Closed = true;
        public void Dispose() { Release.Set(); }
    }
    private sealed class LateOpenBus : ICanBackend, ILinBackend
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();
        public bool Opened;
        public int Closes;
        public string Description => "Fixture";
        public string Status() => "Fixture";
        public void Open(CanBusSettings settings) => Open(19200);
        public void Open(int baudrate) { Entered.Set(); Release.Wait(); Opened = true; }
        public void Send(CanFrame frame) { }
        public CanFrame? Read(int timeoutMs) => null;
        public byte[]? Request(byte id, int length, LinChecksum checksum, int timeoutMs) => null;
        public void Publish(byte id, byte[] data, LinChecksum checksum) { }
        public void Close() { Interlocked.Increment(ref Closes); Opened = false; }
        public void Dispose() => Release.Set();
    }
}
