using System.Text;
using Testumgebung.Contracts;
using Testumgebung.Instruments.Communication;

namespace Testumgebung.Engine.Tests;

public sealed class PcanBackendContractTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retired_polling_cannot_consume_replacement_frames_and_inflight_reads_delay_channel_reuse(bool fd)
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        using var closed = new ManualResetEventSlim();
        var api = new Api { ReadStatus = 0x20, BeforeRead = () => { entered.Set(); release.Wait(); }, OnClose = closed.Set };
        var settings = new CanBusSettings(500000, fd, 2000000, null, false);
        var sessions = new Testumgebung.Instruments.PreemptibleSession<PcanBackend>(
            () => new PcanBackend("PCAN_USBBUS1", api), (backend, reason) => backend.Preempt(reason), requiresClosed: true);
        sessions.OpenNative(backend => backend.Open(settings));
        var reading = Task.Run(() => { using var access = sessions.Enter(); return sessions.Value.Read(60000); });
        Task? preemption = null;
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            preemption = Task.Run(() => sessions.Preempt("Fixture"));
            Assert.True(closed.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(preemption.IsCompleted);
            Assert.Throws<Testumgebung.Instruments.InstrumentException>(() => sessions.OpenNative(backend => backend.Open(settings)));
            Assert.Equal(1, api.Opens);
            release.Set();
            await Assert.ThrowsAsync<CommunicationException>(() => reading.WaitAsync(TimeSpan.FromSeconds(2)));
            await preemption.WaitAsync(TimeSpan.FromSeconds(2));
            api.BeforeRead = null; api.ReadStatus = 0;
            sessions.OpenNative(backend => backend.Open(settings));
            Assert.Equal(123u, sessions.Value.Read(0)!.Id);
            Assert.Equal(2, api.Reads); Assert.Equal(2, api.Opens);
        }
        finally
        {
            release.Set();
            if (preemption is not null) await preemption.WaitAsync(TimeSpan.FromSeconds(2));
            sessions.DisposeCurrent(backend => backend.Dispose());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_initialization_keeps_fixed_channel_reserved_until_late_release_is_confirmed(bool failedClose)
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var api = new Api { BeforeInitialize = () => { entered.Set(); release.Wait(); } };
        var settings = new CanBusSettings(500000, false, 2000000, null, false);
        var sessions = new Testumgebung.Instruments.PreemptibleSession<PcanBackend>(
            () => new PcanBackend("PCAN_USBBUS1", api), (backend, reason) => backend.Preempt(reason), requiresClosed: true);
        var opening = Task.Run(() => { using var access = sessions.Enter(); sessions.OpenNative(backend => backend.Open(settings)); });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
            sessions.Preempt("Fixture");
            Assert.Equal(0, api.Closes);
            Assert.Throws<Testumgebung.Instruments.InstrumentException>(() => sessions.OpenNative(backend => backend.Open(settings)));
            Assert.Equal(1, api.Opens);
            api.CloseError = failedClose ? 1u : 0u;
            release.Set();
            if (failedClose) await Assert.ThrowsAsync<CommunicationException>(() => opening.WaitAsync(TimeSpan.FromSeconds(2)));
            else await Assert.ThrowsAsync<Testumgebung.Instruments.InstrumentException>(() => opening.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, api.Closes);
            if (failedClose) Assert.Throws<Testumgebung.Instruments.InstrumentException>(() => sessions.OpenNative(backend => backend.Open(settings)));
            else
            {
                sessions.OpenNative(backend => backend.Open(settings));
                Assert.Equal(2, api.Opens); Assert.Equal(1, api.Closes);
            }
        }
        finally { release.Set(); api.CloseError = 0; sessions.DisposeCurrent(backend => backend.Dispose()); }
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preemption_reports_native_close_failure(bool failed)
    {
        var api = new Api(); using var backend = new PcanBackend("PCAN_USBBUS1", api);
        backend.Preempt("idle"); Assert.Equal(0, api.Closes);
        backend.Open(new(500000, false, 2000000, null, false));
        api.CloseError = failed ? 1u : 0u;
        if (failed) Assert.Throws<CommunicationException>(() => backend.Preempt("Fixture"));
        else backend.Preempt("Fixture");
        Assert.Equal(1, api.Closes);
        api.CloseError = 0; backend.Preempt("Retry");
        Assert.Equal(failed ? 2 : 1, api.Closes);
    }

    private sealed class Api : PcanBackend.IPcanApi
    {
        public uint Error { get; set; }
        public uint CloseError;
        public Action? BeforeInitialize;
        public Action? BeforeRead;
        public Action? OnClose;
        public int Reads;
        public uint ReadStatus { get; set; }
        public uint TextStatus { get; set; }
        public byte Type { get; set; }
        public byte Length { get; set; } = 3;
        public int Opens { get; private set; }
        public int Closes { get; private set; }
        public PcanBackend.Native.Msg Written;
        public PcanBackend.Native.MsgFd WrittenFd;
        public string? FdParameters;
        public uint CAN_Initialize(ushort channel, ushort btr0Btr1, byte hwType, uint ioPort, ushort interrupt) { Opens++; BeforeInitialize?.Invoke(); return Error; }
        public uint CAN_InitializeFD(ushort channel, string bitrateFd) { Opens++; FdParameters = bitrateFd; return Error; }
        public uint CAN_Uninitialize(ushort channel) { Closes++; OnClose?.Invoke(); return CloseError; }
        public uint CAN_GetStatus(ushort channel) => Error;
        public uint CAN_Read(ushort channel, out PcanBackend.Native.Msg message, out PcanBackend.Native.Timestamp timestamp)
        {
            Interlocked.Increment(ref Reads); BeforeRead?.Invoke();
            message = new() { ID = 123, MSGTYPE = Type, LEN = Length, DATA = [1, 2, 3, 4, 5, 6, 7, 8] };
            timestamp = default;
            return ReadStatus;
        }
        public uint CAN_ReadFD(ushort channel, out PcanBackend.Native.MsgFd message, out ulong timestamp)
        {
            Interlocked.Increment(ref Reads); BeforeRead?.Invoke();
            message = new() { ID = 123, MSGTYPE = Type, DLC = Length, DATA = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray() };
            timestamp = 0;
            return ReadStatus;
        }
        public uint CAN_Write(ushort channel, ref PcanBackend.Native.Msg message) { Written = message; return Error; }
        public uint CAN_WriteFD(ushort channel, ref PcanBackend.Native.MsgFd message) { WrittenFd = message; return Error; }
        public uint CAN_GetErrorText(uint error, ushort language, StringBuilder buffer) { buffer.Append("driver error"); return TextStatus; }
    }

    public static IEnumerable<object[]> Frames()
    {
        foreach (var fd in new[] { false, true })
            foreach (var extended in new[] { false, true })
                foreach (var remote in new[] { false, true })
                    foreach (var brs in new[] { false, true })
                        yield return [fd, extended, remote, brs];
    }

    [Theory, MemberData(nameof(Frames))]
    public void Frame_flags_and_data_are_preserved_at_the_driver_boundary(bool fd, bool extended, bool remote, bool brs)
    {
        var api = new Api();
        using var backend = new PcanBackend("PCAN_USBBUS1", api);
        Assert.Equal("geschlossen", backend.Status());
        Assert.Contains("PCAN_USBBUS1", backend.Description);
        var settings = new CanBusSettings(500000, fd, 2000000, null, false);
        backend.Open(settings);
        backend.Open(settings);
        Assert.Equal(1, api.Opens);
        Assert.Equal("OK", backend.Status());
        var frame = new CanFrame(123, [1, 2, 3], extended, fd, brs, remote);
        backend.Send(frame);
        var expectedType = (byte)((extended ? 2 : 0) | (remote ? 1 : 0) | (fd ? 4 : 0) | (fd && brs ? 8 : 0));
        if (fd)
        {
            Assert.Equal(expectedType, api.WrittenFd.MSGTYPE);
            Assert.Equal(3, api.WrittenFd.DLC);
            Assert.Equal(frame.Data, api.WrittenFd.DATA.Take(3));
            Assert.Equal(PcanBackend.FdBitrate(500000, 2000000), api.FdParameters);
        }
        else
        {
            Assert.Equal(expectedType, api.Written.MSGTYPE);
            Assert.Equal(3, api.Written.LEN);
            Assert.Equal(frame.Data, api.Written.DATA.Take(3));
        }
        api.Type = expectedType;
        var received = Assert.IsType<CanFrame>(backend.Read(0));
        Assert.Equal(extended, received.Extended);
        Assert.Equal(remote, received.Remote);
        Assert.Equal(fd, received.Fd);
        Assert.Equal(fd && brs, received.BitRateSwitch);
        Assert.Equal(3, received.Data.Length);
        foreach (var type in new byte[] { 0x80, 0x40 })
        {
            api.Type = type;
            Assert.Null(backend.Read(0));
        }
        foreach (var status in new uint[] { 0x20, 0x21 })
        {
            api.ReadStatus = status;
            Assert.Null(backend.Read(0));
        }
        api.ReadStatus = 1;
        Assert.Throws<CommunicationException>(() => backend.Read(0));
        api.Error = 1;
        Assert.Equal("driver error", backend.Status());
        Assert.Throws<CommunicationException>(() => backend.Send(frame));
        api.TextStatus = 1;
        Assert.Equal("Status 0x1", backend.Status());
        backend.Close();
        backend.Close();
        Assert.Equal(1, api.Closes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Failed_open_can_be_retried_without_closing_an_unopened_channel(bool fd)
    {
        var api = new Api { Error = 1 };
        using var backend = new PcanBackend("PCAN_USBBUS1", api);
        var settings = new CanBusSettings(500000, fd, 2000000, "custom", false);
        Assert.Throws<CommunicationException>(() => backend.Open(settings));
        backend.Close();
        Assert.Equal(0, api.Closes);
        api.Error = 0;
        backend.Open(settings);
        Assert.Equal(2, api.Opens);
        if (fd) Assert.Equal("custom", api.FdParameters);
    }
}
