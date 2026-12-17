using Testumgebung.Contracts;

namespace Testumgebung.Instruments;

/// <summary>A session owns exactly one physical device. Native APIs are replaceable for hardware-free contract tests.</summary>
public interface IDaqIoSession : IDisposable
{
    string Identity { get; }
    IReadOnlyList<InstrumentChannel> Channels { get; }
    double Read(string channel);
    void Write(string channel, double value);
}

/// <summary>Shared scalar driver contract, serialized per device identity, with lazy native loading and explicit safe outputs.</summary>
public sealed class DaqIoDevice : IInstrumentDriver, IPreemptibleAdapter, IChannelAwareSafeStateAdapter
{
    private readonly PreemptibleSession<IDaqIoSession> _sessions;
    private readonly bool _nativePreemption;
    private bool CanPreempt => _nativePreemption && (_sessions.Existing is not { } session || session is IPreemptibleAdapter);
    public void Preempt(string reason)
    {
        if (!CanPreempt) throw new InstrumentException("Dieser DAQ-Treiber unterstützt kein gerätespezifisches Unterbrechen; der sichere Zustand wird mit der bestehenden Zugriffssperre und dem bisherigen Zeitbudget versucht.");
        _sessions.Preempt(reason);
    }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate;
    private readonly Func<IDaqIoSession> _open;
    private readonly InstrumentOptions _options;
    // A pooled device may receive heartbeat I/O continuously, including while idle.
    private const int LogCapacity = 300;
    private readonly object _logGate = new();
    private readonly Queue<string> _log = new(LogCapacity);
    private bool _disposed;
    public DaqIoDevice(string adapter, string model, string resource, InstrumentOptions options, Func<IDaqIoSession>? open = null)
    {
        var profile = DaqModels.Get(adapter, model);
        _nativePreemption = adapter == DaqModels.Simulation || profile.Sdk is DaqSdk.Ljm or DaqSdk.UniversalLibrary;
        var connection = adapter == DaqModels.Simulation ? "Simulation" : DaqModels.Connection(profile, options);
        if (string.IsNullOrWhiteSpace(resource) || resource.Equals("ANY", StringComparison.OrdinalIgnoreCase))
            throw new InstrumentException("DAQ-Gerät eindeutig über Seriennummer, Geräte-ID oder Netzwerkadresse auswählen; ANY ist für Prüfplätze nicht erlaubt.");
        Adapter = adapter; Model = profile.Name; Resource = resource; _options = options;
        _gate = Gates.GetOrAdd(adapter + "|" + resource.Trim(), _ => new(1, 1));
        _open = open ?? (() => adapter == DaqModels.Simulation ? new SimulatedDaqIoSession(profile, options) : DaqSessionFactory.Open(profile, connection, resource, options));
        _sessions = new(_open, (session, reason) =>
        {
            if (session is IPreemptibleAdapter preemptible) preemptible.Preempt(reason);
            else throw new InstrumentException("Dieser DAQ-Treiber unterstützt kein gerätespezifisches Unterbrechen.");
        }, requiresClosed: true);
    }
    public string Adapter { get; }
    public string Model { get; }
    public string Resource { get; }
    public string Name => $"{Model} ({Resource})";
    public IReadOnlyList<string> Log
    {
        get { lock (_logGate) return _log.ToArray(); }
    }

    private void Note(string message)
    {
        if (Testumgebung.Contracts.RunTrace.Current is { } trace) Testumgebung.Contracts.RunTrace.Record(trace, "device", new { Resource, Device = Name, Text = message });
        lock (_logGate)
        {
            if (_log.Count == LogCapacity) _log.Dequeue();
            _log.Enqueue(message);
        }
    }
    public IReadOnlyList<InstrumentChannel> Channels => Locked(() => Session().Channels, default);
    private IDaqIoSession Session()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sessions.Value;
    }
    private InstrumentChannel Channel(string name, ChannelAccess? access = null)
    {
        var channel = Session().Channels.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InstrumentException($"{Model}: Kanal „{name}“ nicht vorhanden.");
        if (access.HasValue && !channel.Access.HasFlag(access.Value)) throw new InstrumentException($"{Model}: Zugriff {access} auf „{name}“ nicht erlaubt.");
        return channel;
    }
    public ChannelCapabilities GetCapabilities(string channel)
    {
        return Locked(() => { var info = Channel(channel); return new ChannelCapabilities(info.Unit, info.Min, info.Max); }, default);
    }
    public Task<double> ReadAsync(string channel, CancellationToken cancellationToken) => Run(() =>
    {
        var info = Channel(channel, ChannelAccess.Read);
        var value = Session().Read(info.Name);
        if (!double.IsFinite(value)) throw new InstrumentException($"{Model}: ungültiger Messwert auf {info.Name}.");
        Note($"Lesen {info.Name}: {Scpi.N(value)} {info.Unit}"); return value;
    }, cancellationToken);
    public Task WriteAsync(string channel, double value, CancellationToken cancellationToken) => Run(() =>
    {
        var info = Channel(channel, ChannelAccess.Write);
        if (!double.IsFinite(value) || value < info.Min || value > info.Max || info.Unit == "bool" && value is not (0 or 1))
            throw new InstrumentException($"{Model}: Ausgangswert für {info.Name} außerhalb des zulässigen Bereichs {info.Min}..{info.Max} {info.Unit}.");
        Session().Write(info.Name, value); Note($"Setzen {info.Name}: {Scpi.N(value)} {info.Unit}"); return true;
    }, cancellationToken);
    public Task<InstrumentProbe> ProbeAsync(CancellationToken cancellationToken) => Run(() =>
    {
        var session = Session();
        return new InstrumentProbe(true, session.Identity, session.Channels.Select(channel => $"{channel.Name}: {channel.Access}, {channel.Min}..{channel.Max} {channel.Unit}").ToArray(), Log);
    }, cancellationToken);
    public Task SafeStateAsync(CancellationToken cancellationToken) => SafeStateCoreAsync(null, cancellationToken);
    public Task SafeStateAsync(Action<string, double> channelWritten, CancellationToken cancellationToken)
        => SafeStateCoreAsync(channelWritten, cancellationToken);

    private async Task SafeStateCoreAsync(Action<string, double>? channelWritten, CancellationToken cancellationToken)
    {
        _sessions.RetryPending();
        // Opening or probing a device must not set outputs. Only explicitly configured safe outputs are changed.
        var errors = new List<Exception>();
        foreach (var pair in DaqSettings.Map(_options, "Sichere Ausgänge"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!double.TryParse(pair.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
                    throw new InstrumentException($"Ungültiger sicherer Ausgangswert für {pair.Key}.");
                await WriteAsync(pair.Key, value, cancellationToken).ConfigureAwait(false);
                channelWritten?.Invoke(pair.Key, value);
            }
            catch (Exception error) when (error is not OperationCanceledException) { errors.Add(error); }
        }
        if (errors.Count > 0) throw new InstrumentException("Nicht alle sicheren DAQ-Ausgänge konnten gesetzt werden: " + string.Join("; ", errors.Select(error => error.Message)), new AggregateException(errors));
    }
    private Task<T> Run<T>(Func<T> operation, CancellationToken token) => HardwareExecution.Run(() =>
    {
        return Locked(operation, token);
    }, token);
    private T Locked<T>(Func<T> operation, CancellationToken token)
    {
        using var access = _sessions.Enter();
        var global = !HardwareExecution.IsEmergency || !CanPreempt;
        if (global && !_gate.Wait(TimeSpan.FromSeconds(5), token))
            throw new TimeoutException($"{Name}: Zeitlimit beim Warten auf den Gerätezugriff (5 s).");
        try { return LockedSession(operation, token); }
        finally { if (global) _gate.Release(); }
    }
    private T LockedSession<T>(Func<T> operation, CancellationToken token)
    {
        var gate = _sessions.Gate;
        if (!gate.Wait(TimeSpan.FromSeconds(5), token))
            throw new TimeoutException($"{Name}: Zeitlimit beim Warten auf den Gerätezugriff (5 s).");
        try { token.ThrowIfCancellationRequested(); _sessions.Check(); var value = operation(); _sessions.Check(); token.ThrowIfCancellationRequested(); return value; }
        finally { gate.Release(); }
    }
    public void Dispose()
    {
        Locked(() => { _disposed = true; _sessions.DisposeCurrent(session => session.Dispose()); return true; }, default);
    }
}

internal static class DaqSessionFactory
{
    public static IDaqIoSession Open(DaqModel model, string connection, string resource, InstrumentOptions options)
    {
        try
        {
            return model.Sdk switch
            {
                DaqSdk.Ljm => new LjmIoSession(model, connection, resource, options, NativeLjmApi.Instance),
                DaqSdk.Ud => new UdIoSession(model, connection, resource, options, NativeUdApi.Instance),
                DaqSdk.U12 => new U12IoSession(resource, options, NativeU12Api.Instance),
                _ => new UlIoSession(model, connection, resource, options, NativeUlApi.Instance)
            };
        }
        catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        { throw new InstrumentException($"{model.Name}: {model.Sdk}-Herstellertreiber fehlt, hat die falsche Architektur oder ist inkompatibel. Windows-x64-Laufzeit des Herstellers installieren; siehe Geräteanleitung.", error); }
    }
}
