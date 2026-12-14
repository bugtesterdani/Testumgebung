/**
 * @file
 * @brief Bündelt Operationen und Zustände dreiphasiger Quellen für die konkreten Netzteiltreiber.
 */

using Testumgebung.Contracts;

namespace Testumgebung.Instruments;

/// <summary>
/// Dreiphasige AC-Versorgung aus drei einphasigen Quellen (L1, L2, L3). Die AC6800B ist einphasig; für dreiphasige Prüflinge
/// werden drei Geräte zu einem logischen Gerät zusammengefasst (Abschnitt 10, ADR 0009 offener Punkt). Kanalnamen mit Präfix:
/// <c>L1:VOLT</c>, <c>L2:FREQ</c>, …; ohne Präfix oder mit <c>ALLE:</c> wird auf alle drei Phasen gewirkt (Schreiben an alle,
/// Lesen von L1). Ressource: drei durch „;“ getrennte Adressen; Phasenlage über Optionen informativ.
/// </summary>
public sealed class ThreePhaseAcSource : IInstrumentDriver, IPreemptibleAdapter, IOutputWatchdogConfigurable, IChannelAwareWriteAdapter
{
    public void Preempt(string reason)
    {
        var attempts = _phases.OfType<IPreemptibleAdapter>().Select(phase => HardwareExecution.StartEmergency(() =>
        {
            phase.Preempt(reason);
            return Task.CompletedTask;
        })).ToArray();
        Task.WhenAll(attempts).WaitAsync(TimeSpan.FromMilliseconds(850)).GetAwaiter().GetResult();
    }
    public const string AdapterName = "Dreiphasige AC-Quelle (3× einphasig)";
    public static readonly string[] Phases = ["L1", "L2", "L3"];

    private readonly IInstrumentDriver[] _phases;

    public ThreePhaseAcSource(string resource, IReadOnlyList<IInstrumentDriver> phases)
    {
        if (phases.Count != 3) throw new InstrumentException("Dreiphasige AC-Quelle: genau drei Phasenquellen erforderlich.");
        _phases = [.. phases];
        Resource = resource;
        Channels = BuildChannels(phases[0].Channels);
    }

    public string Adapter => AdapterName;
    public string Name => $"Dreiphasige AC-Quelle ({_phases[0].Model})";
    public string Model => "3× " + _phases[0].Model;
    public string Resource { get; }
    public IReadOnlyList<InstrumentChannel> Channels { get; }
    public IReadOnlyList<string> Log => _phases.SelectMany((iInstrumentDriver, index) => iInstrumentDriver.Log.Select(log => $"[{Phases[index]}] {log}")).ToList();

    private static IReadOnlyList<InstrumentChannel> BuildChannels(IReadOnlyList<InstrumentChannel> single)
    {
        var list = new List<InstrumentChannel>();
        foreach (var phase in Phases)
            foreach (var channel in single)
                list.Add(channel with { Name = $"{phase}:{channel.Name}", Description = $"{phase}: {channel.Description}" });
        // gemeinsame Kanäle auf alle drei Phasen
        foreach (var channel2 in single.Where(channel3 => channel3.Access.HasFlag(ChannelAccess.Write)))
            list.Add(channel2 with { Name = $"ALLE:{channel2.Name}", Description = $"Alle Phasen: {channel2.Description}" });
        return list;
    }

    /// <summary>Kanal „L2:VOLT“ → (Phase 1, „VOLT“); „ALLE:FREQ“ bzw. „FREQ“ → (-1, „FREQ“).</summary>
    private (int Phase, string Channel) Split(string channel)
    {
        var colon = channel.IndexOf(':');
        if (colon < 0) return (-1, channel);
        var prefix = channel[..colon];
        var rest = channel[(colon + 1)..];
        if (prefix.Equals("ALLE", StringComparison.OrdinalIgnoreCase)) return (-1, rest);
        var index = Array.FindIndex(Phases, path => path.Equals(prefix, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? (index, rest) : (-1, channel);
    }

    public void ConfigureOutputWatchdog(string channel, double seconds)
    {
        var (phase, inner) = Split(channel);
        if (phase < 0)
            foreach (var component in _phases.OfType<IOutputWatchdogConfigurable>()) component.ConfigureOutputWatchdog(inner, seconds);
        else if (_phases[phase] is IOutputWatchdogConfigurable component) component.ConfigureOutputWatchdog(inner, seconds);
    }

    public ChannelCapabilities GetCapabilities(string channel)
    {
        var (phase, inner) = Split(channel);
        return _phases[phase < 0 ? 0 : phase].GetCapabilities(inner);
    }

    public Task<double> ReadAsync(string channel, CancellationToken cancellationToken)
    {
        var (phase, inner) = Split(channel);
        return _phases[phase < 0 ? 0 : phase].ReadAsync(inner, cancellationToken); // „ALLE“/ohne Präfix liest L1
    }

    public Task WriteAsync(string channel, double value, CancellationToken cancellationToken)
        => WriteCoreAsync(channel, value, null, cancellationToken);

    public Task WriteAsync(string channel, double value, Action<string> channelWritten, CancellationToken cancellationToken)
        => WriteCoreAsync(channel, value, channelWritten, cancellationToken);

    private async Task WriteCoreAsync(string channel, double value, Action<string>? channelWritten, CancellationToken cancellationToken)
    {
        var (phase, inner) = Split(channel);
        if (phase >= 0)
        {
            await WritePhaseAsync(phase, inner, value, channelWritten, cancellationToken).ConfigureAwait(false);
            return;
        }
        for (var index = 0; index < _phases.Length; index++)
            await WritePhaseAsync(index, inner, value, channelWritten, cancellationToken).ConfigureAwait(false);
    }

    private async Task WritePhaseAsync(int phase, string channel, double value, Action<string>? channelWritten, CancellationToken cancellationToken)
    {
        await _phases[phase].WriteAsync(channel, value, cancellationToken).ConfigureAwait(false);
        channelWritten?.Invoke($"{Phases[phase]}:{channel}");
    }

    public Task SafeStateAsync(CancellationToken cancellationToken)
    {
        if (!HardwareExecution.IsEmergency) return SafeStateNormalAsync(cancellationToken);
        var attempts = _phases.Select(phase => HardwareExecution.StartEmergency(() => phase.SafeStateAsync(cancellationToken))).ToArray();
        var completion = Task.WhenAll(attempts);
        try { completion.GetAwaiter().GetResult(); }
        catch (Exception) { throw new InstrumentException("Sicherer Zustand einer Phase fehlgeschlagen.", completion.Exception!); }
        return Task.CompletedTask;
    }

    private async Task SafeStateNormalAsync(CancellationToken cancellationToken)
    {
        // jede Phase einzeln in den sicheren Zustand – ein Fehler darf die anderen nicht verhindern
        var attempts = _phases.Select(phase => Task.Run(async () =>
        {
            try { await phase.SafeStateAsync(cancellationToken).ConfigureAwait(false); return null; }
            catch (Exception ex) { return ex; }
        }, CancellationToken.None)).ToArray();
        var errors = (await Task.WhenAll(attempts).ConfigureAwait(false)).OfType<Exception>().ToArray();
        if (errors.Length > 0) throw new InstrumentException("Sicherer Zustand einer Phase fehlgeschlagen: " + string.Join("; ", errors.Select(error => error.Message)), new AggregateException(errors));
    }

    public async Task<InstrumentProbe> ProbeAsync(CancellationToken cancellationToken)
    {
        var details = new List<string>();
        var ok = true;
        for (var index = 0; index < 3; index++)
        {
            var probe = await _phases[index].ProbeAsync(cancellationToken).ConfigureAwait(false);
            ok &= probe.Ok;
            details.Add($"{Phases[index]}: {(probe.Ok ? "OK" : "Fehler")} – {probe.Identity}");
            details.AddRange(probe.Details.Select(detail => $"  {Phases[index]} {detail}"));
        }
        return new InstrumentProbe(ok, $"Dreiphasig: {string.Join(" / ", _phases.Select(iInstrumentDriver => iInstrumentDriver.Resource))}", details, Log);
    }

    public void Dispose()
    {
        foreach (var iInstrumentDriver in _phases) iInstrumentDriver.Dispose();
    }
}
