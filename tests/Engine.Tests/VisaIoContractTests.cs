using Testumgebung.Instruments;

namespace Testumgebung.Engine.Tests;

public sealed class VisaIoContractTests
{
    private const int Timeout = unchecked((int)0xbfff0015);
    private sealed class Api : IVisaApi
    {
        public int RmStatus, OpenStatus, WriteStatus, ClearStatus;
        public int DeviceCloseStatus, ManagerCloseStatus;
        public Action? BeforeOpen;
        public Action<uint>? BeforeClose;
        public Func<uint, int>? CloseResult;
        public bool PartialWrite, FailAttribute;
        public int Opens;
        public List<uint> Closed = [];
        public List<(uint Attribute, ulong Value)> Attributes = [];
        public Queue<(int Status, byte[] Bytes)> Reads = [];
        public byte[] Written = [];
        public Action? BeforeRead;
        public Action? OnTerminate;
        public int Terminations;
        public int Terminate(uint vi) { Terminations++; OnTerminate?.Invoke(); return 0; }
        public int OpenDefaultRM(out uint rm) { rm = 10; return RmStatus; }
        public int Open(uint rm, string resource, uint mode, uint timeout, out uint vi) { Opens++; BeforeOpen?.Invoke(); vi = 20; return OpenStatus; }
        public int Close(uint vi) { Closed.Add(vi); BeforeClose?.Invoke(vi); return CloseResult?.Invoke(vi) ?? (vi == 20 ? DeviceCloseStatus : ManagerCloseStatus); }
        public int Read(uint vi, byte[] buffer, uint count, out uint read)
        {
            BeforeRead?.Invoke(); var next = Reads.Count > 0 ? Reads.Dequeue() : (Timeout, Array.Empty<byte>());
            next.Item2.CopyTo(buffer, 0); read = (uint)next.Item2.Length; return next.Item1;
        }
        public int Write(uint vi, byte[] buffer, uint count, out uint written)
        { Written = buffer.ToArray(); written = PartialWrite ? count - 1 : count; return WriteStatus; }
        public int Clear(uint vi) => ClearStatus;
        public void SetAttribute(uint vi, uint attribute, ulong value)
        { if (FailAttribute) throw new InstrumentException("attribute failure"); Attributes.Add((attribute, value)); }
        public string Describe(uint vi, int status) => "controlled error";
        public void Check(uint vi, int status, string call) { if (status < 0) throw new InstrumentException(call); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Failed_close_status_is_reported_and_only_unreleased_handles_are_retried(bool deviceFails, bool managerFails)
    {
        var api = new Api();
        using var io = new VisaIo("TEST::INSTR", api);
        await io.WriteAsync([1], TimeSpan.FromSeconds(1), default);
        api.DeviceCloseStatus = deviceFails ? -1 : 0; api.ManagerCloseStatus = managerFails ? -1 : 0;
        var error = Assert.Throws<InstrumentException>(() => io.Preempt("Fixture"));
        Assert.Contains("viClose", error.Message); Assert.Equal(new uint[] { 20, 10 }, api.Closed);
        if (deviceFails && managerFails) Assert.Equal(2, Assert.IsType<AggregateException>(error.InnerException).InnerExceptions.Count);
        api.DeviceCloseStatus = api.ManagerCloseStatus = 0;
        io.Preempt("Retry");
        var expected = !managerFails ? new uint[] { 20, 10 } : deviceFails ? new uint[] { 20, 10, 20, 10 } : new uint[] { 20, 10, 10 };
        Assert.Equal(expected, api.Closed);
        io.Dispose(); Assert.Equal(expected, api.Closed);
        await Assert.ThrowsAsync<InstrumentException>(() => io.ClearAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scpi_owner_retains_failed_visa_release_for_coordinator_and_disposal_retries(bool dispose)
    {
        var api = new Api();
        var io = new VisaIo("TEST::INSTR", api);
        using var session = new ScpiSession(() => io) { CheckErrors = false };
        using var driver = new KeysightAc6800Source("AC6802B", session);
        await session.WriteAsync("OUTP ON");
        var coordinator = new Testumgebung.Persistence.Stations.StationCoordinator(new(), new Testumgebung.Hardware.ResourceManager());
        SafeStateIsolationTests.Field<Dictionary<string, Testumgebung.Contracts.IHardwareAdapter>>(coordinator.Pool, "_devices").Add("visa", driver);
        api.DeviceCloseStatus = api.ManagerCloseStatus = -1;
        var problems = coordinator.PreemptAllEmergency("Fixture");
        Assert.Contains(problems, problem => problem.Contains("visa") && problem.Contains("Gerätesitzung") && problem.Contains("Ressourcenmanager"));
        Assert.Equal(new uint[] { 20, 10 }, api.Closed);
        api.DeviceCloseStatus = api.ManagerCloseStatus = 0;
        if (dispose) session.Dispose();
        else Assert.Empty(coordinator.PreemptAllEmergency("Retry"));
        Assert.Equal(new uint[] { 20, 10, 20, 10 }, api.Closed); Assert.Equal(1, api.Opens);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public async Task Emergency_safe_rounds_retry_retired_visa_release_before_opening_the_exclusive_replacement(int failures)
    {
        var closes = 0;
        var old = new Api { CloseResult = _ => Interlocked.Increment(ref closes) <= failures ? -1 : 0 };
        var replacement = new Api { BeforeOpen = () => Assert.True(Volatile.Read(ref closes) >= failures + 2L) };
        var connections = 0;
        using var session = new ScpiSession(() => new VisaIo("EXCLUSIVE::INSTR", Interlocked.Increment(ref connections) == 1 ? old : replacement)) { CheckErrors = false };
        using var driver = new KeysightAc6800Source("AC6802B", session);
        await session.WriteAsync("OUTP ON");
        var setup = new Testumgebung.Persistence.Stations.StationSetup
        {
            Sicherheit = new() { Notabschaltung = new() { JeGeraet = 1, Gesamtbudget = 5, GnadenfristProzesse = 0 } }
        };
        var coordinator = new Testumgebung.Persistence.Stations.StationCoordinator(setup, new Testumgebung.Hardware.ResourceManager());
        SafeStateIsolationTests.Field<Dictionary<string, Testumgebung.Contracts.IHardwareAdapter>>(coordinator.Pool, "_devices").Add("visa", driver);
        var emergency = new Testumgebung.Presentation.EmergencyStop(coordinator, () => { }, _ => { });
        try
        {
            emergency.Trigger(new(Testumgebung.Contracts.EmergencyTrigger.Test, DateTimeOffset.UtcNow, null, "VISA retry"));
            var result = await emergency.Completion!.WaitAsync(TimeSpan.FromSeconds(6));
            Assert.Contains(result.Problems, problem => problem.Contains("visa") && problem.Contains("viClose"));
            if (failures == int.MaxValue)
            {
                Assert.Equal(1, connections); Assert.Empty(replacement.Written);
                Assert.Contains(result.FirstAttemptProblems, problem => problem.Contains("viClose"));
                Assert.Equal(6, closes);
            }
            else
            {
                Assert.Equal(2, connections); Assert.Equal(1, replacement.Opens);
                Assert.Equal("OUTP OFF\n", System.Text.Encoding.ASCII.GetString(replacement.Written));
                Assert.Equal(failures + 2, closes);
                Assert.Equal(failures == 4, result.FirstAttemptProblems.Count > 0);
            }
        }
        finally { old.CloseResult = null; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_setup_cleanup_retains_partial_handles_for_later_dispose(bool attributeFailure)
    {
        var api = new Api { OpenStatus = attributeFailure ? 0 : -1, FailAttribute = attributeFailure,
            DeviceCloseStatus = -1, ManagerCloseStatus = -1 };
        using var io = new VisaIo("TEST::INSTR", api);
        await Assert.ThrowsAsync<InstrumentException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), default));
        Assert.Equal(attributeFailure ? new uint[] { 20, 10 } : new uint[] { 10 }, api.Closed);
        api.DeviceCloseStatus = api.ManagerCloseStatus = 0;
        io.Dispose();
        Assert.Equal(attributeFailure ? new uint[] { 20, 10, 20, 10 } : new uint[] { 10, 10 }, api.Closed);
    }

    [Fact]
    public async Task Native_close_exceptions_do_not_skip_the_resource_manager_or_lose_the_handles()
    {
        var api = new Api(); using var io = new VisaIo("TEST::INSTR", api);
        await io.WriteAsync([1], TimeSpan.FromSeconds(1), default);
        api.BeforeClose = _ => throw new IOException("native close exception");
        Assert.Throws<InstrumentException>(() => io.Preempt("Fixture"));
        Assert.Equal(new uint[] { 20, 10 }, api.Closed);
        api.BeforeClose = null; io.Dispose();
        Assert.Equal(new uint[] { 20, 10, 20, 10 }, api.Closed);
    }

    [Fact]
    public async Task Preemption_during_native_open_keeps_late_failed_handles_reachable_in_the_scpi_owner()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var api = new Api { BeforeOpen = () => { entered.Set(); release.Wait(); }, DeviceCloseStatus = -1, ManagerCloseStatus = -1 };
        var io = new VisaIo("TEST::INSTR", api);
        using var session = new ScpiSession(() => io) { CheckErrors = false };
        var write = session.WriteAsync("MUST NOT BE SENT");
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            Assert.Throws<InstrumentException>(() => session.Preempt("Fixture"));
            Assert.Empty(api.Closed);
            release.Set(); await Assert.ThrowsAsync<InstrumentException>(() => write.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Empty(api.Written); Assert.Equal(new uint[] { 20, 10 }, api.Closed);
            api.DeviceCloseStatus = api.ManagerCloseStatus = 0;
            session.Preempt("Retry");
            Assert.Equal(new uint[] { 20, 10, 20, 10 }, api.Closed);
        }
        finally { release.Set(); api.DeviceCloseStatus = api.ManagerCloseStatus = 0; }
    }

    [Fact]
    public async Task Preempt_terminates_a_blocked_read_clears_and_closes_without_session_lock()
    {
        using var entered = new ManualResetEventSlim();
        using var released = new ManualResetEventSlim();
        var api = new Api { BeforeRead = () => { entered.Set(); released.Wait(); }, OnTerminate = released.Set };
        using var io = new VisaIo("TEST::INSTR", api);
        var read = io.ReadAsync(TimeSpan.FromMinutes(1), default);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            io.Preempt("Fixture");
            await Assert.ThrowsAsync<InstrumentException>(() => read.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, api.Terminations);
            Assert.Equal(new uint[] { 20, 10 }, api.Closed);
            await Assert.ThrowsAsync<InstrumentException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), default));
            io.Preempt("Again"); Assert.Equal(1, api.Terminations);
        }
        finally { released.Set(); }
    }

    [Fact]
    public async Task Discard_reads_pending_bytes_without_device_clear_or_reopening()
    {
        var api = new Api { ClearStatus = -1 };
        api.Reads.Enqueue((0, "IDN reply\n"u8.ToArray()));
        using var io = new VisaIo("TEST::INSTR", api);
        var discarded = await io.DiscardInputAsync(TimeSpan.Zero, default);
        Assert.Equal(10, discarded.ByteCount);
        Assert.Equal("IDN reply\n", System.Text.Encoding.ASCII.GetString(discarded.Preview));
        Assert.Equal(1, api.Opens); Assert.Empty(api.Closed);
        api.Reads.Enqueue((0, "12.5\n"u8.ToArray()));
        await io.WriteAsync("MEAS?\n"u8.ToArray(), TimeSpan.FromSeconds(1), default);
        Assert.Equal("12.5\n", System.Text.Encoding.ASCII.GetString((await io.ReadAsync(TimeSpan.FromSeconds(1), default)).Data));
        Assert.Equal(1, api.Opens);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(0x3fff0005, true)]
    [InlineData(0x3fff0006, false)]
    [InlineData(1, false)]
    [InlineData(Timeout, false)]
    public async Task Read_preserves_bytes_and_end_of_message_status(int status, bool end)
    {
        var api = new Api();
        api.Reads.Enqueue((Timeout, [])); api.Reads.Enqueue((0, [])); api.Reads.Enqueue((status, [1, 0, 10, 255]));
        using var io = new VisaIo("TEST::INSTR", api);
        await io.ClearAsync(default); Assert.Equal(0, api.Opens);
        var chunk = await io.ReadAsync(TimeSpan.FromSeconds(1), default);
        Assert.Equal(new byte[] { 1, 0, 10, 255 }, chunk.Data); Assert.Equal(end, chunk.End);
        Assert.Equal(1, api.Opens);
        await io.WriteAsync([5, 6], TimeSpan.Zero, default);
        Assert.Equal(new byte[] { 5, 6 }, api.Written); Assert.Equal(1, api.Opens);
        Assert.Contains((0x3fff001au, 1UL), api.Attributes);
        await io.ClearAsync(default);
        io.Dispose(); io.Dispose();
        Assert.Equal(new uint[] { 20, 10 }, api.Closed);
    }

    [Theory]
    [InlineData("rm")]
    [InlineData("open")]
    [InlineData("attribute")]
    public async Task Failed_session_setup_releases_open_handles(string failure)
    {
        var api = new Api { RmStatus = failure == "rm" ? -1 : 0, OpenStatus = failure == "open" ? -1 : 0, FailAttribute = failure == "attribute" };
        using var io = new VisaIo("TEST::INSTR", api);
        await Assert.ThrowsAsync<InstrumentException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), default));
        Assert.Equal(failure == "attribute" ? new uint[] { 20, 10 } : failure == "open" ? new uint[] { 10 } : Array.Empty<uint>(), api.Closed);
        api.FailAttribute = false; api.OpenStatus = 0; api.RmStatus = 0;
        await io.WriteAsync([2], TimeSpan.FromSeconds(1), default);
        Assert.Equal(new byte[] { 2 }, api.Written);
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("error")]
    [InlineData("partial")]
    public async Task Write_reports_driver_errors_and_partial_transfers(string failure)
    {
        var api = new Api { WriteStatus = failure == "timeout" ? Timeout : failure == "error" ? -1 : 0, PartialWrite = failure == "partial" };
        using var io = new VisaIo("TEST::INSTR", api);
        if (failure == "timeout") await Assert.ThrowsAsync<TimeoutException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), default));
        else await Assert.ThrowsAsync<InstrumentException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), default));
    }

    [Fact]
    public async Task Read_reports_errors_timeout_and_cancellation_without_opening_cancelled_session()
    {
        var api = new Api();
        using var io = new VisaIo("TEST::INSTR", api);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => io.ReadAsync(TimeSpan.FromSeconds(1), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => io.WriteAsync([1], TimeSpan.FromSeconds(1), cancelled.Token));
        Assert.Equal(0, api.Opens);
        await Assert.ThrowsAsync<TimeoutException>(() => io.ReadAsync(TimeSpan.Zero, default));
        api.Reads.Enqueue((-1, []));
        await Assert.ThrowsAsync<InstrumentException>(() => io.ReadAsync(TimeSpan.FromSeconds(1), default));
        using var during = new CancellationTokenSource(); api.BeforeRead = during.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => io.ReadAsync(TimeSpan.FromSeconds(1), during.Token));
        api.ClearStatus = -1;
        await Assert.ThrowsAsync<InstrumentException>(() => io.ClearAsync(default));
    }
}
